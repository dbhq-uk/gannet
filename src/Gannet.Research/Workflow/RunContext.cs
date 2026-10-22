using System.Collections.Concurrent;
using Gannet.Core.Citations;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Prompts;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow;

/// <summary>Everything one run needs that is not saved: clients, services, and the page text held in memory.</summary>
public sealed class RunContext
{
    public required string RunId { get; init; }
    public required ResearchRequest Request { get; init; }
    public required ModelHandle Main { get; init; }
    public required ModelHandle Fast { get; init; }
    public required ISearchProvider Search { get; init; }
    public required ReaderChain Readers { get; init; }
    public required CredibilityScorer Credibility { get; init; }
    public required PromptLibrary Prompts { get; init; }
    public required ICitationStyle CitationStyle { get; init; }
    public required TimeProvider Time { get; init; }
    public int MaxPageCharacters { get; init; } = 8000;
    public int Concurrency { get; init; } = 4;

    /// <summary>Page text by source, for this run only. Never written anywhere.</summary>
    public ConcurrentDictionary<SourceId, string> Pages { get; } = new();

    /// <summary>Search snippets by source, for this run only. Never written anywhere.</summary>
    public ConcurrentDictionary<SourceId, string> Snippets { get; } = new();

    public ResearchBudget Budget => Request.Budget;

    /// <summary>An emitter that raises each run event through the workflow's own event stream, stamped with the run clock.</summary>
    public Func<RunEvent, ValueTask> EmitterFor(IWorkflowContext context, CancellationToken ct) =>
        e => context.AddEventAsync(new GannetWorkflowEvent(e with { At = Time.GetUtcNow() }), ct);
}

/// <summary>Carries a gannet <see cref="RunEvent"/> through Agent Framework's event stream.</summary>
public sealed class GannetWorkflowEvent(RunEvent runEvent) : WorkflowEvent(runEvent)
{
    public RunEvent RunEvent { get; } = runEvent;
}
