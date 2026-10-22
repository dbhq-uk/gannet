using System.Text.Json;
using Gannet.Core.Citations;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

/// <summary>A RunContext over the scripted world, plus a way to run one executor and collect its events.</summary>
internal sealed class Harness
{
    public Harness(ResearchMode mode = ResearchMode.Fixed, int rounds = 1, Func<string, IReadOnlyList<SearchHit>>? search = null)
    {
        World = new ScriptedResearch(search);
        var handle = new ModelHandle("scripted", World.Model, new ModelCapabilities(32768, true));
        Context = new RunContext
        {
            RunId = "r_testtesttest",
            Request = new ResearchRequest
            {
                Question = "How do gannets dive?",
                Owner = "local",
                MainModel = "scripted",
                Search = "fake",
                Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = rounds, MaxSections = 4 },
            },
            Main = handle,
            Fast = handle,
            Search = World.Search,
            Readers = new ReaderChain([World.Reader]),
            Credibility = new CredibilityScorer(CredibilityRules.LoadDefault()),
            Prompts = new PromptLibrary(null),
            CitationStyle = CitationStyles.Get("apa"),
            Time = TimeProvider.System,
        };
        Initial = new ResearchState { RunId = Context.RunId, Question = Context.Request.Question, Mode = mode };
    }

    public ScriptedResearch World { get; }

    public FakeSearchProvider Search => World.Search;

    public FakePageReader Reader => World.Reader;

    public ScriptedChatClient Model => World.Model;

    public Dictionary<string, Func<IReadOnlyList<ChatMessage>, ChatResponse>> Overrides => World.Overrides;

    public TaskCompletionSource? ExtractGate
    {
        get => World.ExtractGate;
        set => World.ExtractGate = value;
    }

    public RunContext Context { get; }

    public ResearchState Initial { get; }

    /// <summary>
    /// Every event raised by every <see cref="RunStepAsync"/> call on this harness, in order. A step that throws returns
    /// no list, so a test about a failing step reads its events here.
    /// </summary>
    public List<RunEvent> AllEvents { get; } = [];

    /// <summary>Runs one executor on a state and collects the events it raised.</summary>
    public async Task<(ResearchState Output, List<RunEvent> Events)> RunStepAsync(Executor executor, ResearchState input)
    {
        var workflow = new WorkflowBuilder(executor).WithOutputFrom(executor).Build();
        var events = new List<RunEvent>();
        ResearchState? output = null;
        await using var run = await InProcessExecution.RunStreamingAsync(workflow, input);
        await foreach (var evt in run.WatchStreamAsync())
        {
            switch (evt)
            {
                case GannetWorkflowEvent g:
                    events.Add(g.RunEvent);
                    AllEvents.Add(g.RunEvent);
                    break;
                case WorkflowOutputEvent o when o.Data is ResearchState s:
                    output = s;
                    break;
                case ExecutorFailedEvent f:
                    throw f.Data as Exception ?? new InvalidOperationException($"Executor {f.ExecutorId} failed.");
                case WorkflowErrorEvent e:
                    throw e.Exception ?? new InvalidOperationException("Workflow failed.");
            }

            if (output is not null)
            {
                break;
            }
        }

        return (output ?? throw new InvalidOperationException("No output."), events);
    }

    /// <summary>
    /// Fails if scripted page text or a scripted snippet reached anything that is saved: any event that is not
    /// transient, or the serialised state. Run it at the end of every executor test that returns a state (AGENTS.md
    /// rule 2). The failure message names the event type or "run state", and never repeats the saved text.
    /// </summary>
    public static void AssertNoSentinelSaved(IEnumerable<RunEvent> events, ResearchState state)
    {
        AssertNoSentinelInEvents(events);
        if (JsonSerializer.Serialize(state, GannetJson.Options).Contains(ScriptedResearch.PageSentinel, StringComparison.Ordinal))
        {
            Assert.Fail("The saved run state holds page text or a snippet (the test sentinel).");
        }
    }

    /// <summary>The same check for events alone, for a failure path where no state exists.</summary>
    public static void AssertNoSentinelInEvents(IEnumerable<RunEvent> events)
    {
        foreach (var e in events.Where(e => e is not ITransientEvent))
        {
            if (JsonSerializer.Serialize(e, GannetJson.Options).Contains(ScriptedResearch.PageSentinel, StringComparison.Ordinal))
            {
                Assert.Fail($"A saved {e.GetType().Name} event holds page text or a snippet (the test sentinel).");
            }
        }
    }
}
