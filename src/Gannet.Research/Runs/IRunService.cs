using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Storage;

namespace Gannet.Research.Runs;

/// <summary>The one way front ends start, follow and manage runs. Every method checks the caller can see the run.</summary>
public interface IRunService
{
    Task<RunRecord> StartAsync(ResearchRequest request, CancellationToken ct);

    Task<RunRecord?> GetAsync(string id, Caller caller, CancellationToken ct);

    Task<IReadOnlyList<RunSummary>> ListAsync(Caller caller, bool all, CancellationToken ct);

    /// <summary>Past events, then live ones until the run finishes. Empty for a run the caller cannot see.</summary>
    IAsyncEnumerable<RunEvent> WatchAsync(string id, Caller caller, CancellationToken ct);

    /// <summary>The events saved so far, and no wait: for a live run what it has published, for a stored run its saved log. Empty for a run the caller cannot see.</summary>
    Task<IReadOnlyList<RunEvent>> EventsAsync(string id, Caller caller, CancellationToken ct);

    /// <summary>Waits until something changes or the wait ends, then returns the run and its progress.</summary>
    Task<RunView?> WaitAsync(string id, Caller caller, TimeSpan wait, CancellationToken ct);

    Task<bool> CancelAsync(string id, Caller caller, CancellationToken ct);

    Task<bool> ResumeAsync(string id, Caller caller, CancellationToken ct);

    Task<bool> DeleteAsync(string id, Caller caller, CancellationToken ct);

    Task<RunSummary?> FindPreviousAsync(Caller caller, string question, CancellationToken ct);

    bool HasActiveRuns { get; }
}
