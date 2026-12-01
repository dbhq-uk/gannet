using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Gannet.Core.Citations;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow.Executors;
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

    /// <summary>
    /// Called, on the step's own thread, the moment the plan is known. The plan event itself reaches the run service
    /// through the workflow's event stream, which can lag behind the steps; a run stopped in that gap would otherwise
    /// be saved without its plan.
    /// </summary>
    public Action<ResearchPlan>? PlanKnown { get; init; }

    /// <summary>Where the extract and write steps keep each finished piece, so a resumed run does not redo it. Null means nothing is kept.</summary>
    public StepProgress? Progress { get; init; }

    /// <summary>The most characters of one search snippet that are kept in memory.</summary>
    public const int MaxSnippetCharacters = 1000;

    // Page text and snippets by source, for this run only. Never written anywhere. Private so that every write goes
    // through StorePage and StoreSnippet, which cap what is kept.
    private readonly ConcurrentDictionary<SourceId, string> pages = new();
    private readonly ConcurrentDictionary<SourceId, string> snippets = new();

    /// <summary>Keeps a page's text for this run, cut to <see cref="MaxPageCharacters"/>. Returns what was kept.</summary>
    public string StorePage(SourceId id, string text)
    {
        var kept = ExecutorText.Cut(text, MaxPageCharacters);
        pages[id] = kept;
        return kept;
    }

    /// <summary>Keeps a search snippet for this run, cut to <see cref="MaxSnippetCharacters"/>. Returns what was kept.</summary>
    public string StoreSnippet(SourceId id, string text)
    {
        var kept = ExecutorText.Cut(text, MaxSnippetCharacters);
        snippets[id] = kept;
        return kept;
    }

    public bool TryGetPage(SourceId id, [NotNullWhen(true)] out string? text) => pages.TryGetValue(id, out text);

    public bool TryGetSnippet(SourceId id, [NotNullWhen(true)] out string? text) => snippets.TryGetValue(id, out text);

    /// <summary>Cancels the whole run. RunService sets it. Agent Framework does not pass the caller's token into an executor, so every executor links this with its own.</summary>
    public CancellationToken RunCancellation { get; init; }

    /// <summary>A token source that cancels when either the handler's token or the run's token does.</summary>
    public CancellationTokenSource LinkCancellation(CancellationToken handlerToken) =>
        CancellationTokenSource.CreateLinkedTokenSource(handlerToken, RunCancellation);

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
