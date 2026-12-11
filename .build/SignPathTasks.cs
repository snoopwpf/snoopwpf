using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Cake.Common.Diagnostics;
using Cake.Core;
using Cake.Core.IO;

public static class SignPathTasks
{
    private static class SigningRequestStatus
    {
        public const string Completed = nameof(Completed);
        public const string Denied = nameof(Denied);
        public const string Failed = nameof(Failed);
        public const string Cancelled = nameof(Cancelled);
    }

    public static string SignPathApiUrl => "https://app.signpath.io/api/v1";
    public static TimeSpan ServiceUnavailableRetryTimeout = TimeSpan.FromSeconds(3);
    public static TimeSpan DefaultHttpClientTimeout = TimeSpan.FromSeconds(15);
    public static TimeSpan UploadAndDownloadRequestTimeout = TimeSpan.FromSeconds(15);
    public static TimeSpan WaitForCompletionRetryTimeout = TimeSpan.FromSeconds(5);
    public static int WaitForCompletionRetryAttempts = 100;

    public static string GetSigningRequestUrl(string organizationId, string signingRequestId)
    {
        return $"{SignPathApiUrl}/{organizationId}/SignRequests/{signingRequestId}";
    }

    private static string GetSignPathAppVeyorIntegrationUrl(string organizationId, string projectSlug, string signingPolicySlug)
    {
        return $"{SignPathApiUrl}/{organizationId}/Integrations/AppVeyor?ProjectSlug={projectSlug}&SigningPolicySlug={signingPolicySlug}";
    }

    public static async Task<string> GetSigningRequestUrlViaAppVeyor(
        ICakeContext context,
        string authToken,
        string organizationId,
        string projectSlug,
        string signingPolicySlug)
    {
        var environment = context.Environment;
        var content = new
        {
            AccountName = environment.GetEnvironmentVariable("APPVEYOR_ACCOUNT_NAME"),
            ProjectSlug = environment.GetEnvironmentVariable("APPVEYOR_PROJECT_SLUG"),
            BuildVersion = environment.GetEnvironmentVariable("APPVEYOR_BUILD_VERSION"),
            BuildId = int.Parse(environment.GetEnvironmentVariable("APPVEYOR_BUILD_ID") ?? "0"),
            JobId = environment.GetEnvironmentVariable("APPVEYOR_JOB_ID")
        };

        using var httpClient = CreateAuthorizedHttpClient(authToken, DefaultHttpClientTimeout);
        var response = await httpClient.PostAsync(
            new Uri(GetSignPathAppVeyorIntegrationUrl(organizationId, projectSlug, signingPolicySlug)),
            new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json"));
        await response.AssertStatusCode(HttpStatusCode.Created);

        var location = response.Headers.Location ?? throw new Exception("SignPath did not return the location of the signing request.");
        context.Information("Signing request created: {0}", location.AbsoluteUri.Replace("api/v1", "Web", StringComparison.Ordinal));
        return location.AbsoluteUri;
    }

    public static async Task DownloadSignedArtifactFromUrl(
        ICakeContext context,
        string apiToken,
        string signingRequestUrl,
        FilePath outputPath)
    {
        using var defaultHttpClient = CreateAuthorizedHttpClient(apiToken, DefaultHttpClientTimeout);
        var downloadUrl = await GetSignedArtifactUrl(context, defaultHttpClient, signingRequestUrl);
        context.Information("Signed artifact is available: {0}", downloadUrl);

        using var downloadHttpClient = CreateAuthorizedHttpClient(apiToken, UploadAndDownloadRequestTimeout);
        using var response = await SendGetRequestWithRetry(context, downloadHttpClient, downloadUrl);
        await using var downloadStream = await response.Content.ReadAsStreamAsync();

        Directory.CreateDirectory(outputPath.GetDirectory().FullPath);
        await using var fileStream = File.Open(outputPath.FullPath, FileMode.Create);
        await downloadStream.CopyToAsync(fileStream);
        context.Information("Signed artifact downloaded to: {0}", outputPath.FullPath);
    }

    private static async Task<string> GetSignedArtifactUrl(ICakeContext context, HttpClient httpClient, string signingRequestUrl)
    {
        string? signedArtifactUrl = null;
        string? signingRequestStatus = null;

        await ExecuteWithRetry(
            context,
            async () =>
            {
                using var response = await SendGetRequestWithRetry(context, httpClient, signingRequestUrl);
                var json = JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? throw new Exception("Empty response.");
                signingRequestStatus = json["status"]?.GetValue<string>() ?? throw new Exception("Missing status.");
                signedArtifactUrl = signingRequestStatus switch
                {
                    SigningRequestStatus.Completed => json["signedArtifactLink"]?.GetValue<string>() ?? throw new Exception("Missing signedArtifactLink."),
                    SigningRequestStatus.Failed => null,
                    SigningRequestStatus.Denied => null,
                    SigningRequestStatus.Cancelled => null,
                    _ => throw new Exception(signingRequestStatus)
                };
            },
            WaitForCompletionRetryTimeout,
            WaitForCompletionRetryAttempts);

        return signedArtifactUrl ?? throw new Exception($"Signing Request {signingRequestStatus}");
    }

    private static HttpClient CreateAuthorizedHttpClient(string apiToken, TimeSpan timeout)
    {
        return new HttpClient
        {
            Timeout = timeout,
            DefaultRequestHeaders =
            {
                Authorization = new AuthenticationHeaderValue("Bearer", apiToken)
            }
        };
    }

    private static async Task<HttpResponseMessage> SendGetRequestWithRetry(ICakeContext context, HttpClient httpClient, string url)
    {
        HttpResponseMessage? response = null;

        await ExecuteWithRetry(
            context,
            async () =>
            {
                response = await httpClient.SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(url)));
                await response.AssertStatusCode(HttpStatusCode.OK);
            },
            ServiceUnavailableRetryTimeout,
            retryAttempts: 3);

        return response!;
    }

    private static async Task ExecuteWithRetry(ICakeContext context, Func<Task> action, TimeSpan delay, int retryAttempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action();
                return;
            }
            catch (Exception exception) when (attempt < retryAttempts)
            {
                context.Debug("Attempt #{0} failed with '{1}'. Retrying in {2}...", attempt, exception.Message, delay);
                await Task.Delay(delay);
            }
        }
    }

    private static async Task AssertStatusCode(this HttpResponseMessage response, HttpStatusCode statusCode)
    {
        if (response.StatusCode == statusCode)
        {
            return;
        }

        var content = await response.Content.ReadAsStringAsync();
        string details;

        try
        {
            details = JsonNode.Parse(content) is JsonObject json
                ? string.Join(Environment.NewLine, json.Select(x => x.Value?.ToString()))
                : content;
        }
        catch (JsonException)
        {
            details = content;
        }

        throw new Exception($"[{response.StatusCode}] {details}");
    }
}
