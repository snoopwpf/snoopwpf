namespace Snoop.Agent;

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

/// <summary>
/// Entry point injected into the target process by Snoop.InjectorLauncher.
/// Serves line-delimited JSON requests on the named pipe "snoop-agent-{pid}".
/// </summary>
public static class AgentHost
{
    private static readonly object SyncRoot = new();
    private static Thread? listenerThread;

    public static string PipeName => "snoop-agent-" + Environment.ProcessId;

    /// <summary>
    /// Called by the injector (ExecuteInDefaultAppDomain-style signature). Starts the pipe listener once and returns.
    /// </summary>
    public static int Start(string argument)
    {
        lock (SyncRoot)
        {
            if (listenerThread is not null)
            {
                return 0;
            }

            BindingErrorCollector.Install();

            listenerThread = new Thread(Listen)
            {
                IsBackground = true,
                Name = "Snoop.Agent pipe listener"
            };
            listenerThread.Start();
        }

        return 0;
    }

    private static void Listen()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.None);
                pipe.WaitForConnection();

                // No BOM: a BOM written with AutoFlush blocks a zero-buffer pipe until the other side reads.
                var encoding = new UTF8Encoding(false);
                using var reader = new StreamReader(pipe, encoding);
                using var writer = new StreamWriter(pipe, encoding) { AutoFlush = true };

                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    writer.WriteLine(Handle(line));
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine("Snoop.Agent: " + exception);
                Thread.Sleep(100);
            }
        }
    }

    private static string Handle(string requestLine)
    {
        try
        {
            var request = JsonNode.Parse(requestLine) as JsonObject ?? new JsonObject();
            var command = request["command"]?.ToString() ?? string.Empty;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return Error("NO_APPLICATION", "Application.Current is null in the target process.");
            }

            var result = dispatcher.Invoke(() => Commands.Execute(command, request), DispatcherPriority.Send);
            return result.ToJsonString();
        }
        catch (Exception exception)
        {
            return Error("EXCEPTION", exception.GetType().Name + ": " + exception.Message);
        }
    }

    internal static string Error(string code, string message)
    {
        return new JsonObject { ["error"] = code, ["message"] = message }.ToJsonString();
    }

    internal static JsonSerializerOptions JsonOptions { get; } = new() { WriteIndented = false };
}
