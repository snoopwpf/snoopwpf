namespace Snoop.Agent;

using System.Diagnostics;

/// <summary>
/// Collects WPF data binding trace errors from the moment the agent is injected.
/// </summary>
internal sealed class BindingErrorCollector : TraceListener
{
    private const int MaxErrors = 500;
    private static readonly List<string> Errors = new();
    private static bool installed;
    private string pending = string.Empty;

    public static void Install()
    {
        if (installed)
        {
            return;
        }

        installed = true;
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorCollector());
    }

    public static List<string> Snapshot(bool clear)
    {
        lock (Errors)
        {
            var copy = Errors.ToList();
            if (clear)
            {
                Errors.Clear();
            }

            return copy;
        }
    }

    public override void Write(string? message)
    {
        this.pending += message;
    }

    public override void WriteLine(string? message)
    {
        var line = this.pending + message;
        this.pending = string.Empty;
        lock (Errors)
        {
            if (Errors.Count >= MaxErrors)
            {
                Errors.RemoveAt(0);
            }

            Errors.Add(line);
        }
    }
}
