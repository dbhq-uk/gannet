using System.Runtime.CompilerServices;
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
        Task.FromResult<IReadOnlyList<RunSummary>>([.. Runs.Values.Where(r => (all && caller.IsAdmin) || r.Owner == caller.Owner).Select(RunSummary.From)]);

    public async IAsyncEnumerable<RunEvent> WatchAsync(string id, Caller caller, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            yield break;
        }

        foreach (var e in Events.GetValueOrDefault(id) ?? [])
        {
            yield return e;
        }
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

    public Task<bool> DeleteAsync(string id, Caller caller, CancellationToken ct)
    {
        Deleted.Add(id);
        Runs.Remove(id);
        return Task.FromResult(true);
    }

    public Task<RunSummary?> FindPreviousAsync(Caller caller, string question, CancellationToken ct) => Task.FromResult(Previous);
}
