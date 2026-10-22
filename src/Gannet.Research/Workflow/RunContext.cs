using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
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

    /// <summary>The most characters of one search snippet that are kept in memory.</summary>
    public const int MaxSnippetCharacters = 1000;

    // Page text and snippets by source, for this run only. Never written anywhere. Private so that every write goes
    // through StorePage and StoreSnippet, which cap what is kept.
    private readonly ConcurrentDictionary<SourceId, string> pages = new();
    private readonly ConcurrentDictionary<SourceId, string> snippets = new();

    /// <summary>Keeps a page's text for this run, cut to <see cref="MaxPageCharacters"/>. Returns what was kept.</summary>
    public string StorePage(SourceId id, string text)
    {
        var kept = Cut(text, MaxPageCharacters);
        pages[id] = kept;
        return kept;
    }

    /// <summary>Keeps a search snippet for this run, cut to <see cref="MaxSnippetCharacters"/>. Returns what was kept.</summary>
    public string StoreSnippet(SourceId id, string text)
    {
        var kept = Cut(text, MaxSnippetCharacters);
        snippets[id] = kept;
        return kept;
    }

    public bool TryGetPage(SourceId id, [NotNullWhen(true)] out string? text) => pages.TryGetValue(id, out text);

    public bool TryGetSnippet(SourceId id, [NotNullWhen(true)] out string? text) => snippets.TryGetValue(id, out text);

    // Hard cut that never ends on half a surrogate pair. The readers already cut at a paragraph or space; this is
    // the backstop that makes the limit a fact about the store, not a hope about every caller.
    private static string Cut(string text, int maxCharacters)
    {
        maxCharacters = Math.Max(0, maxCharacters);
        if (text.Length <= maxCharacters)
        {
            return text;
        }

        var end = maxCharacters;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
        {
            end--;
        }

        return text[..end];
    }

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
