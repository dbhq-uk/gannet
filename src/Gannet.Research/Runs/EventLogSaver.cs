using Gannet.Core.Events;
using Gannet.Core.Storage;

namespace Gannet.Research.Runs;

/// <summary>
/// Rewrites a running run's saved event log as it goes, so a hard kill (out of memory, power loss) loses little. It
/// saves when a new step starts, and otherwise at most once per interval. There is no trailing save, so a hard kill can
/// lose the events of the last quiet spell, up to the interval (5 seconds). Saves never overlap: a
/// request that arrives during a save is folded into one more save straight after it. The log is the same redacted,
/// non-transient log the final save writes.
/// </summary>
internal sealed class EventLogSaver(IRunStore store, LiveRun run, TimeProvider time, TimeSpan interval, Action<Exception> onFault)
{
    private readonly object gate = new();
    private Task current = Task.CompletedTask;
    private bool saving;
    private bool pending;
    private bool closed;
    private string? lastStep;
    private DateTimeOffset lastSave = time.GetUtcNow();

    /// <summary>The step an event starts, or null for an event that is not the mark of a new step.</summary>
    internal static string? StepOf(RunEvent e) => e switch
    {
        PlanReady => "plan",
        SearchStarted => "search",
        SourceScored => "score",
        FindingsExtracted => "extract",
        GapChecked => "gap-check",
        SectionStarted => "write",
        ReportReady => "assemble",
        _ => null,
    };

    public void OnEvent(RunEvent e)
    {
        var step = StepOf(e);
        var now = time.GetUtcNow();
        lock (gate)
        {
            if (closed)
            {
                return;
            }

            var newStep = step is not null && step != lastStep;
            if (step is not null)
            {
                lastStep = step;
            }

            if (!newStep && now - lastSave < interval)
            {
                return;
            }

            if (saving)
            {
                pending = true;
                return;
            }

            saving = true;
            current = Task.Run(SaveLoopAsync);
        }
    }

    /// <summary>Completes when every save asked for so far has been written.</summary>
    public Task FlushAsync()
    {
        lock (gate)
        {
            return current;
        }
    }

    /// <summary>Stops further saves and waits for the one in flight, so the final save is the last write.</summary>
    public Task CloseAsync()
    {
        lock (gate)
        {
            closed = true;
            return current;
        }
    }

    private async Task SaveLoopAsync()
    {
        while (true)
        {
            lock (gate)
            {
                pending = false;
                lastSave = time.GetUtcNow();
            }

            try
            {
                await store.SaveEventsAsync(run.Id, run.Snapshot(), CancellationToken.None);
            }
            catch (Exception e)
            {
                // A failed mid-run save must not stop the run; the next save, or the final one, writes the log.
                onFault(e);
            }

            lock (gate)
            {
                if (!pending)
                {
                    saving = false;
                    return;
                }
            }
        }
    }
}
