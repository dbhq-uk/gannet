using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Storage;
using Gannet.Research.Runs;

namespace Gannet.Web.Tests.Ui;

public sealed class FakeRunService : IRunService
{
    public List<ResearchRequest> Started { get; } = [];
    public List<string> Cancelled { get; } = [];
    public List<string> Resumed { get; } = [];
    public List<string> Deleted { get; } = [];
    public Dictionary<string, RunRecord> Runs { get; } = [];
    public Dictionary<string, List<RunEvent>> Events { get; } = [];
    public RunSummary? Previous { get; set; }

    /// <summary>When set, <see cref="StartAsync"/> waits for it, so a test can look at the page while a start is in flight.</summary>
    public TaskCompletionSource? StartGate { get; set; }

    /// <summary>A live feed per run id. While one is set, <see cref="WatchAsync"/> yields what is pushed to it until it is completed.</summary>
    public Dictionary<string, LiveFeed> Feeds { get; } = [];

    /// <summary>How many <see cref="WatchAsync"/> enumerations are open right now.</summary>
    public int OpenWatchers => Volatile.Read(ref openWatchers);

    private readonly object watcherLock = new();
    private int openWatchers;
    private TaskCompletionSource released = Completed();

    /// <summary>Completes once no <see cref="WatchAsync"/> enumeration is open (it is complete already while none has been opened).</summary>
    public Task AllWatchersReleased => released.Task;

    private static TaskCompletionSource Completed()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }

    public bool HasActiveRuns => false;

    public static RunRecord Record(string id, RunStatus status, string owner = "dan", string question = "How do gannets dive?", string? report = null) => new()
    {
        Id = id,
        Owner = owner,
        Question = question,
        Request = new ResearchRequest { Question = question, Owner = owner, MainModel = "scripted", Search = "fake" },
        Status = status,
        CreatedAt = new DateTimeOffset(2026, 10, 19, 9, 0, 0, TimeSpan.Zero),
        ReportMarkdown = report,
    };

    public async Task<RunRecord> StartAsync(ResearchRequest request, CancellationToken ct)
    {
        if (StartGate is { } gate)
        {
            await gate.Task;
        }

        Started.Add(request);
        var record = Record("r_newrunnewrun", RunStatus.Queued, request.Owner, request.Question);
        Runs[record.Id] = record;
        return record;
    }

    public Task<RunRecord?> GetAsync(string id, Caller caller, CancellationToken ct) =>
        Task.FromResult(Runs.TryGetValue(id, out var r) && caller.CanSee(r.Owner) ? r : null);

    public Task<IReadOnlyList<RunSummary>> ListAsync(Caller caller, bool all, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RunSummary>>([.. Runs.Values.Where(r => (all && caller.IsAdmin) || string.Equals(r.Owner, caller.Owner, StringComparison.OrdinalIgnoreCase)).Select(RunSummary.From)]);

    public async IAsyncEnumerable<RunEvent> WatchAsync(string id, Caller caller, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            yield break;
        }

        lock (watcherLock)
        {
            if (openWatchers++ == 0)
            {
                released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        try
        {
            if (Feeds.TryGetValue(id, out var feed))
            {
                await foreach (var (e, processed) in feed.Reader.ReadAllAsync(ct))
                {
                    yield return e;

                    // Asking for the next event means the page is done with this one.
                    processed.TrySetResult();
                }

                yield break;
            }

            foreach (var e in Events.GetValueOrDefault(id) ?? [])
            {
                yield return e;
            }
        }
        finally
        {
            lock (watcherLock)
            {
                if (--openWatchers == 0)
                {
                    released.TrySetResult();
                }
            }
        }
    }

    /// <summary>When set, <see cref="EventsAsync"/> waits for it, so a test can look at the page before its events arrive.</summary>
    public TaskCompletionSource? EventsGate { get; set; }

    public async Task<IReadOnlyList<RunEvent>> EventsAsync(string id, Caller caller, CancellationToken ct)
    {
        if (EventsGate is { } gate)
        {
            await gate.Task;
        }

        return await GetAsync(id, caller, ct) is null ? [] : [.. Events.GetValueOrDefault(id) ?? []];
    }

    public async Task<RunView?> WaitAsync(string id, Caller caller, TimeSpan wait, CancellationToken ct) =>
        await GetAsync(id, caller, ct) is { } r ? new RunView(r, RunProgress.From(Events.GetValueOrDefault(id) ?? [])) : null;

    public Task<bool> CancelAsync(string id, Caller caller, CancellationToken ct)
    {
        Cancelled.Add(id);
        return Task.FromResult(true);
    }

    public Task<bool> ResumeAsync(string id, Caller caller, CancellationToken ct)
    {
        Resumed.Add(id);
        return Task.FromResult(true);
    }

    /// <summary>As the real service: a run the caller cannot see is unknown, so nothing is deleted.</summary>
    public Task<bool> DeleteAsync(string id, Caller caller, CancellationToken ct)
    {
        if (!Runs.TryGetValue(id, out var run) || !caller.CanSee(run.Owner))
        {
            return Task.FromResult(false);
        }

        Deleted.Add(id);
        Runs.Remove(id);
        return Task.FromResult(true);
    }

    public Task<RunSummary?> FindPreviousAsync(Caller caller, string question, CancellationToken ct) => Task.FromResult(Previous);
}

/// <summary>Events pushed by a test into a watching page. <see cref="PushAsync"/> returns once the page has taken the event in.</summary>
public sealed class LiveFeed
{
    private readonly Channel<(RunEvent Event, TaskCompletionSource Processed)> channel = Channel.CreateUnbounded<(RunEvent, TaskCompletionSource)>();

    internal ChannelReader<(RunEvent Event, TaskCompletionSource Processed)> Reader => channel.Reader;

    public Task PushAsync(RunEvent e)
    {
        var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Writer.TryWrite((e, processed));
        return processed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public void Complete() => channel.Writer.TryComplete();

    /// <summary>Ends the feed with an error, as a failing store would.</summary>
    public void Fault(Exception error) => channel.Writer.TryComplete(error);
}
