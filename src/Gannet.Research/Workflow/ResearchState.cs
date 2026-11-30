using Gannet.Core.Domain;

namespace Gannet.Research.Workflow;

/// <summary>
/// The message that flows along the graph. Checkpoints hold it, so it must never carry page text or snippets:
/// those stay in <see cref="RunContext"/>.
/// </summary>
public sealed record ResearchState
{
    public required string RunId { get; init; }
    public required string Question { get; init; }
    public required ResearchMode Mode { get; init; }
    public ResearchPlan? Plan { get; init; }
    public IReadOnlyList<Source> Sources { get; init; } = [];
    public IReadOnlyList<Finding> Findings { get; init; } = [];
    public IReadOnlyList<string> SearchesRun { get; init; } = [];

    /// <summary>The queries the next search step should start from: the plan's in round 0, the gap check's after.</summary>
    public IReadOnlyList<PlannedQuery> PendingQueries { get; init; } = [];

    /// <summary>0 for the first search round; each follow-up round adds one.</summary>
    public int Round { get; init; }

    /// <summary>Page reads attempted in this run, counted against the budget.</summary>
    public int PagesRead { get; init; }

    /// <summary>Set by the gap check when the graph should loop back to search.</summary>
    public bool SearchAgain { get; init; }

    public IReadOnlyList<ReportSection> Sections { get; init; } = [];
    public Report? Report { get; init; }
    public UsageTotals Usage { get; init; } = UsageTotals.Zero;
}
