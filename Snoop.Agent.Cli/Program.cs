namespace Snoop.Agent.Cli;

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// snoop-agent &lt;pid&gt; &lt;command&gt; [key=value ...]
/// Injects Snoop.Agent.Payload into a running WPF process (through Snoop.InjectorLauncher) on first use, then sends
/// one command over the named pipe "snoop-agent-{pid}" and prints the answer.
/// </summary>
public static class Program
{
    private const string Usage = @"usage: snoop-agent <pid> <command> [key=value ...]

commands:
  ping                                  check the agent is injected and answering
  windows                               list WPF windows with title and DataContext type
  tree [target=] [depth=6] [kind=visual|logical] [full=true]
                                        element tree as text; layout panels are hidden unless full=true
  find selector=                        elements matching a selector
  inspect target=                       properties, bindings (with errors) and DataContext type of one element
  datacontext [target=] [path=A.B[0].C] [items=30]
                                        walk the DataContext with a property path and describe the value
  bindingErrors [clear=true]            WPF binding errors traced since the agent was injected
  screenshot [target=] [file=]          render a window or element to PNG (works when covered or hidden)
  click target=                         click a button in-process (Click event + Command), no mouse or focus needed
  execute [target=] path= [parameter=]  execute an ICommand found on the DataContext path; parameter=@dc passes the target's DataContext
  set target= property= value=          set a dependency property and push the binding to its source

selectors: e12 (ref) | #NameOrAutomationId | TypeName | TypeName ""text"" ; append :nth(n) to pick one match";

    public static int Main(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[0], out var processId))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var request = new JsonObject { ["command"] = args[1] };
        foreach (var argument in args.Skip(2))
        {
            var separator = argument.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                Console.Error.WriteLine($"Expected key=value, got '{argument}'.");
                return 2;
            }

            request[argument.Substring(0, separator)] = ParseValue(argument.Substring(separator + 1));
        }

        try
        {
            EnsureInjected(processId);
            var response = Send(processId, request.ToJsonString());
            return Print(response);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("error: " + exception.Message);
            return 1;
        }
    }

    private static JsonNode? ParseValue(string text)
    {
        if (bool.TryParse(text, out var boolean))
        {
            return boolean;
        }

        if (int.TryParse(text, out var number))
        {
            return number;
        }

        return text;
    }

    private static string PipeName(int processId) => "snoop-agent-" + processId;

    private static bool PipeExists(int processId)
    {
        // File.Exists on \\.\pipe\ paths is unreliable; probing with a short connect is not.
        try
        {
            using var probe = new NamedPipeClientStream(".", PipeName(processId), PipeDirection.InOut);
            probe.Connect(200);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static void EnsureInjected(int processId)
    {
        if (PipeExists(processId))
        {
            return;
        }

        using var process = Process.GetProcessById(processId);
        var architecture = Is64BitProcess(process) ? "x64" : "x86";
        var directory = AppContext.BaseDirectory;
        var launcher = Path.Combine(directory, $"Snoop.InjectorLauncher.{architecture}.exe");
        var payload = Path.Combine(directory, "Snoop.Agent.Payload.dll");
        if (!File.Exists(launcher) || !File.Exists(payload))
        {
            throw new InvalidOperationException($"Missing '{launcher}' or '{payload}'. Build Snoop.InjectorLauncher and Snoop.GenericInjector for {architecture}.");
        }

        // Inject a copy: the target keeps the assembly locked until it exits, which would block rebuilding the payload.
        var shadowDirectory = Path.Combine(Path.GetTempPath(), "snoop-agent", File.GetLastWriteTimeUtc(payload).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(shadowDirectory);
        var shadowPayload = Path.Combine(shadowDirectory, Path.GetFileName(payload));
        if (!File.Exists(shadowPayload))
        {
            File.Copy(payload, shadowPayload);
        }

        payload = shadowPayload;

        var startInfo = new ProcessStartInfo(launcher)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-t", processId.ToString(), "-a", payload, "-c", "Snoop.Agent.AgentHost", "-m", "Start", "-s", "agent" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var injector = Process.Start(startInfo)!;
        var output = injector.StandardOutput.ReadToEnd() + injector.StandardError.ReadToEnd();
        injector.WaitForExit();

        var stopwatch = Stopwatch.StartNew();
        while (!PipeExists(processId) && stopwatch.ElapsedMilliseconds < 10000)
        {
            Thread.Sleep(100);
        }

        if (!PipeExists(processId))
        {
            throw new InvalidOperationException($"Injection did not start the agent (injector exit code {injector.ExitCode}).{Environment.NewLine}{output}");
        }
    }

    private static string Send(int processId, string request)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(processId), PipeDirection.InOut);
        pipe.Connect(5000);
        var encoding = new UTF8Encoding(false);
        using var reader = new StreamReader(pipe, encoding);
        using var writer = new StreamWriter(pipe, encoding) { AutoFlush = true };
        writer.WriteLine(request);
        return reader.ReadLine() ?? throw new InvalidOperationException("The agent closed the connection.");
    }

    private static int Print(string response)
    {
        var node = JsonNode.Parse(response);
        if (node?["text"] is JsonValue text)
        {
            Console.Write(text.GetValue<string>());
            return 0;
        }

        Console.WriteLine(node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? response);
        return node?["error"] is null ? 0 : 1;
    }

    private static bool Is64BitProcess(Process process)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            return false;
        }

        return NativeMethods.IsWow64Process(process.Handle, out var isWow64) && !isWow64;
    }
}

internal static class NativeMethods
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWow64Process(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);
}
