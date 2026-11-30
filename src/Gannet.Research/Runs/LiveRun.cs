using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Gannet.Core.Domain;
using Gannet.Core.Events;

namespace Gannet.Research.Runs;

/// <summary>What happened when a worker tried to start a run.</summary>
internal enum BeginResult
{
    Started,
    CancelledWhileQueued,
    AlreadyStarted,
}

/// <summary>A run in progress: its events so far, and everyone watching it.</summary>
internal sealed class LiveRun(string id)
{
    private readonly object gate = new();
    private readonly List<RunEvent> events = [];
    private readonly List<Channel<RunEvent>> watchers = [];
    private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? cancellation;
    private bool cancelRequested;
    private bool finished;

    public string Id { get; } = id;

    /// <summary>Completes when <see cref="Finish"/> has run: the run is saved and its watchers are told.</summary>
    public Task Completion => completed.Task;

    /// <summary>Saves the log during the run. Set by the worker that starts it.</summary>
    public EventLogSaver? Saver { get; set; }

    public ResearchPlan? LastPlan { get; private set; }

    /// <summary>The mode the run started in, from its RunStarted event.</summary>
    public ResearchMode? Mode { get; private set; }

    public bool CancelRequested
    {
        get
        {
            lock (gate)
            {
                return cancelRequested;
            }
        }
    }

    /// <summary>
    /// A worker takes the run. Cancel and Begin are decided under one lock, so a run is either cancelled while queued
    /// (the worker leaves it alone) or started with a token that Cancel can reach.
    /// </summary>
    public BeginResult Begin(CancellationTokenSource source)
    {
        lock (gate)
        {
            if (cancellation is not null)
            {
                return BeginResult.AlreadyStarted;
            }

            if (cancelRequested)
            {
                return BeginResult.CancelledWhileQueued;
            }

            cancellation = source;
            return BeginResult.Started;
        }
    }

    /// <summary>
    /// Marks the run as wanted stopped. True when it had started, and its token is now cancelled; false when it is still
    /// queued, and the caller must finish it.
    /// </summary>
    public async Task<bool> RequestCancelAsync()
    {
        CancellationTokenSource? source;
        lock (gate)
        {
            cancelRequested = true;
            source = cancellation;
        }

        if (source is null)
        {
            return false;
        }

        await source.CancelAsync();
        return true;
    }

    /// <summary>
    /// Fills the log with a resumed run's saved events. The earlier attempt's RunFinished is left out: a resumed log
    /// holds one, the new run's, at its end.  Call it before the run is visible to watchers.
    /// </summary>
    public void Seed(IEnumerable<RunEvent> history, ResearchPlan? savedPlan = null)
    {
        lock (gate)
        {
            events.AddRange(history.Where(e => e is not (ITransientEvent or RunFinished)));
            Mode = events.OfType<RunStarted>().FirstOrDefault()?.Mode ?? Mode;
            // The saved record's plan covers a log that never read PlanReady back (a stop in the stream's lag), so a second stop keeps it.
            LastPlan = events.OfType<PlanReady>().LastOrDefault()?.Plan ?? savedPlan ?? LastPlan;
        }
    }

    /// <summary>The plan as soon as a step has made it, ahead of its event in the stream, so a stop never saves a run without it.</summary>
    public void NotePlan(ResearchPlan plan)
    {
        lock (gate)
        {
            LastPlan = plan;
        }
    }

    public void Publish(RunEvent e)
    {
        lock (gate)
        {
            // Transient events (section text as it is written) go to watchers only. The log, and so the saved log, never has them.
            if (e is not ITransientEvent)
            {
                events.Add(e);
            }

            if (e is PlanReady plan)
            {
                LastPlan = plan.Plan;
            }

            if (e is RunStarted started)
            {
                Mode = started.Mode;
            }

            foreach (var watcher in watchers)
            {
                watcher.Writer.TryWrite(e);
            }

            changed.TrySetResult();
            changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public IReadOnlyList<RunEvent> Snapshot()
    {
        lock (gate)
        {
            return [.. events];
        }
    }

    public async IAsyncEnumerable<RunEvent> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        List<RunEvent> history;
        var channel = Channel.CreateUnbounded<RunEvent>();
        lock (gate)
        {
            history = [.. events];
            if (finished)
            {
                channel.Writer.Complete();
            }
            else
            {
                watchers.Add(channel);
            }
        }

        try
        {
            foreach (var e in history)
            {
                yield return e;
            }

            await foreach (var e in channel.Reader.ReadAllAsync(ct))
            {
                yield return e;
            }
        }
        finally
        {
            lock (gate)
            {
                watchers.Remove(channel);
            }
        }
    }

    public async Task WaitForChangeAsync(TimeSpan wait, CancellationToken ct)
    {
        Task task;
        lock (gate)
        {
            if (finished)
            {
                return;
            }

            task = changed.Task;
        }

        try
        {
            await task.WaitAsync(wait, ct);
        }
        catch (TimeoutException)
        {
            // Nothing changed in time; the caller gets the current state.
        }
    }

    public void Finish()
    {
        lock (gate)
        {
            finished = true;
            foreach (var watcher in watchers)
            {
                watcher.Writer.TryComplete();
            }

            changed.TrySetResult();
        }

        completed.TrySetResult();
    }
}
