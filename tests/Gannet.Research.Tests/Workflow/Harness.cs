using System.Text.Json;
using Gannet.Core.Citations;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Core.Storage;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

/// <summary>
/// A RunContext over the scripted world, plus a way to run one executor and collect its events.
/// The sentinel guard (AGENTS.md rule 2) is automatic: every event raised through the harness, every state an executor
/// returns through <see cref="RunStepAsync"/> and every <see cref="SearchSession"/> made through <see cref="Session"/> is
/// recorded, and <see cref="Dispose"/> fails the test if the scripted page text or a snippet reached any of them.
/// So a test must dispose its harness (<c>using var h = new Harness()</c>), and code under test must get its sessions
/// and emitters from the harness (<see cref="Session"/>, <see cref="Recording"/>).
/// </summary>
internal sealed class Harness : IDisposable
{
    private readonly object recordGate = new();
    private readonly List<RunEvent> recorded = [];
    private readonly List<(SearchSession Session, ResearchState Start)> sessions = [];
    private readonly List<ResearchState> outputs = [];
    private readonly int rounds;
    private readonly CancellationToken runCancellation;
    private readonly IBlobStore? progressStore;
    private readonly int maxPages;

    public Harness(ResearchMode mode = ResearchMode.Fixed, int rounds = 1, Func<string, IReadOnlyList<SearchHit>>? search = null, ModelCapabilities? capabilities = null, CancellationToken runCancellation = default, IBlobStore? progressStore = null, int maxPages = 6)
    {
        this.progressStore = progressStore;
        this.maxPages = maxPages;
        this.rounds = rounds;
        this.runCancellation = runCancellation;
        World = new ScriptedResearch(search);
        Handle = new ModelHandle("scripted", World.Model, capabilities ?? new ModelCapabilities(32768, true));
        Context = Build(new ReaderChain([World.Reader]), 4);
        Initial = new ResearchState { RunId = Context.RunId, Question = Context.Request.Question, Mode = mode };
    }

    private ModelHandle Handle { get; }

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

    /// <summary>The same run over a different page reader and tool concurrency, for a test that needs to control reads.</summary>
    public RunContext ContextWith(IPageReader reader, int concurrency) => Build(new ReaderChain([reader]), concurrency);

    private RunContext Build(ReaderChain readers, int concurrency) => new()
    {
        RunId = "r_testtesttest",
        Request = new ResearchRequest
        {
            Question = "How do gannets dive?",
            Owner = "local",
            MainModel = "scripted",
            Search = "fake",
            Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = maxPages, MaxRounds = rounds, MaxSections = 4 },
        },
        Main = Handle,
        Fast = Handle,
        Search = World.Search,
        Readers = readers,
        Credibility = new CredibilityScorer(CredibilityRules.LoadDefault()),
        Prompts = new PromptLibrary(null),
        CitationStyle = CitationStyles.Get("apa"),
        Time = TimeProvider.System,
        Concurrency = concurrency,
        RunCancellation = runCancellation,
        Progress = progressStore is null ? null : new StepProgress(progressStore, "r_testtesttest"),
    };

    /// <summary>
    /// Every event raised through this harness (by <see cref="RunStepAsync"/>, by a <see cref="Session"/> or by a
    /// <see cref="Recording"/> emitter), in order. A step that throws returns no list, so a test about a failing step
    /// reads its events here.
    /// </summary>
    public IReadOnlyList<RunEvent> AllEvents
    {
        get
        {
            lock (recordGate)
            {
                return [.. recorded];
            }
        }
    }

    /// <summary>
    /// An emitter that records each event for the guard, then passes it on. Use it for any code under test that takes an
    /// emitter; do not write a bare one.
    /// </summary>
    public Func<RunEvent, ValueTask> Recording(Func<RunEvent, ValueTask>? inner = null) =>
        e =>
        {
            Record(e);
            return inner is null ? ValueTask.CompletedTask : inner(e);
        };

    /// <summary>
    /// A search session whose events and final state are checked by the guard when the harness is disposed.
    /// The state it will be checked from is the one it starts from, with the session's sources and reads applied.
    /// </summary>
    public SearchSession Session(ResearchState? state = null, RunContext? context = null, Func<RunEvent, ValueTask>? emit = null)
    {
        var start = state ?? Initial;
        var session = new SearchSession(context ?? Context, start, Recording(emit));
        lock (recordGate)
        {
            sessions.Add((session, start));
        }

        return session;
    }

    /// <summary>Fails the test if the scripted page text reached anything recorded. Runs when the harness is disposed.</summary>
    public void Dispose()
    {
        AssertNoSentinelInEvents(AllEvents);
        List<(SearchSession Session, ResearchState Start)> snapshot;
        List<ResearchState> returned;
        lock (recordGate)
        {
            snapshot = [.. sessions];
            returned = [.. outputs];
        }

        foreach (var (session, start) in snapshot)
        {
            AssertNoSentinelInState(session.ApplyTo(start));
        }

        foreach (var state in returned)
        {
            AssertNoSentinelInState(state);
        }
    }

    private void Record(RunEvent e)
    {
        lock (recordGate)
        {
            recorded.Add(e);
        }
    }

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
                    Record(g.RunEvent);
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

        if (output is null)
        {
            throw new InvalidOperationException("No output.");
        }

        lock (recordGate)
        {
            outputs.Add(output);
        }

        return (output, events);
    }

    /// <summary>
    /// Fails if scripted page text or a scripted snippet reached anything that is saved: any event that is not
    /// transient, or the serialised state. Run it at the end of every executor test that returns a state (AGENTS.md
    /// rule 2). The failure message names the event type or "run state", and never repeats the saved text.
    /// </summary>
    public static void AssertNoSentinelSaved(IEnumerable<RunEvent> events, ResearchState state)
    {
        AssertNoSentinelInEvents(events);
        AssertNoSentinelInState(state);
    }

    /// <summary>The same check for a state alone.</summary>
    public static void AssertNoSentinelInState(ResearchState state)
    {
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
