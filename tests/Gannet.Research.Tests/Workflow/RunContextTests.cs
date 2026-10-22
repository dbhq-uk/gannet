using Gannet.Core.Citations;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;

namespace Gannet.Research.Tests.Workflow;

public class RunContextTests
{
    private sealed class NoClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static RunContext Make(TimeProvider time, ResearchBudget? budget = null)
    {
        var model = new ModelHandle("m", new NoClient(), new ModelCapabilities(32_000, true));
        return new RunContext
        {
            RunId = "r_abcdefghijkm",
            Request = new ResearchRequest { Question = "Q", Owner = "local", MainModel = "m", Search = "fake", Budget = budget ?? new ResearchBudget() },
            Main = model,
            Fast = model,
            Search = new FakeSearchProvider("fake", _ => []),
            Readers = new ReaderChain([]),
            Credibility = new CredibilityScorer(CredibilityRules.LoadDefault()),
            Prompts = new PromptLibrary(null),
            CitationStyle = CitationStyles.All[0],
            Time = time,
        };
    }

    [YieldsOutput(typeof(string))]
    private sealed class EmitExecutor(RunContext run, RunEvent toEmit) : Executor<string>("emit")
    {
        public override async ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            await run.EmitterFor(context, cancellationToken)(toEmit);
            await context.YieldOutputAsync("done", cancellationToken);
        }
    }

    [Fact]
    public async Task The_emitter_raises_the_run_event_through_the_workflow_stamped_with_the_run_clock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 21, 9, 30, 0, TimeSpan.Zero));
        var run = Make(clock);
        var executor = new EmitExecutor(run, new SectionStarted(0, 3, "Intro"));
        var workflow = new WorkflowBuilder(executor).WithOutputFrom(executor).Build();

        GannetWorkflowEvent? seen = null;
        await using var streaming = await InProcessExecution.RunStreamingAsync(workflow, "go");
        await foreach (var evt in streaming.WatchStreamAsync())
        {
            if (evt is GannetWorkflowEvent g)
            {
                seen = g;
            }
            else if (evt is WorkflowErrorEvent error)
            {
                Assert.Fail($"Workflow failed: {error.Exception}");
            }
            else if (evt is WorkflowOutputEvent)
            {
                break;
            }
        }

        Assert.NotNull(seen);
        var started = Assert.IsType<SectionStarted>(seen.RunEvent);
        Assert.Equal("Intro", started.Title);
        Assert.Equal(clock.GetUtcNow(), started.At);
    }

    private static RunContext WithMaxPageCharacters(int max)
    {
        var run = Make(TimeProvider.System);
        return new RunContext
        {
            RunId = run.RunId,
            Request = run.Request,
            Main = run.Main,
            Fast = run.Fast,
            Search = run.Search,
            Readers = run.Readers,
            Credibility = run.Credibility,
            Prompts = run.Prompts,
            CitationStyle = run.CitationStyle,
            Time = run.Time,
            MaxPageCharacters = max,
        };
    }

    [Fact]
    public void Page_text_and_snippets_are_held_per_run_in_memory_and_start_empty()
    {
        var run = Make(TimeProvider.System);
        Assert.False(run.TryGetPage(new SourceId(1), out _));
        Assert.False(run.TryGetSnippet(new SourceId(1), out _));

        run.StorePage(new SourceId(1), "page");
        run.StoreSnippet(new SourceId(1), "snippet");
        Assert.True(run.TryGetPage(new SourceId(1), out var page));
        Assert.Equal("page", page);
        Assert.True(run.TryGetSnippet(new SourceId(1), out var snippet));
        Assert.Equal("snippet", snippet);

        var other = Make(TimeProvider.System);
        Assert.False(other.TryGetPage(new SourceId(1), out _));
    }

    [Fact]
    public void A_stored_page_is_cut_to_the_page_character_limit()
    {
        var run = WithMaxPageCharacters(100);

        var kept = run.StorePage(new SourceId(1), new string('x', 5000));

        Assert.Equal(100, kept.Length);
        Assert.True(run.TryGetPage(new SourceId(1), out var page));
        Assert.Equal(100, page.Length);
    }

    [Fact]
    public void A_page_within_the_limit_is_kept_whole_and_storing_again_replaces_it()
    {
        var run = WithMaxPageCharacters(100);

        run.StorePage(new SourceId(1), "short");
        run.StorePage(new SourceId(1), "newer");

        Assert.True(run.TryGetPage(new SourceId(1), out var page));
        Assert.Equal("newer", page);
    }

    [Fact]
    public void A_page_cut_never_ends_on_half_a_surrogate_pair()
    {
        var run = WithMaxPageCharacters(11);
        var text = new string('a', 10) + "😀" + "tail";

        var kept = run.StorePage(new SourceId(1), text);

        Assert.Equal(new string('a', 10), kept);
        Assert.False(char.IsHighSurrogate(kept[^1]));
    }

    [Fact]
    public void A_snippet_is_cut_to_1000_characters_without_splitting_a_surrogate_pair()
    {
        var run = Make(TimeProvider.System);

        run.StoreSnippet(new SourceId(1), new string('s', 5000));
        run.StoreSnippet(new SourceId(2), new string('s', 999) + "😀");

        Assert.True(run.TryGetSnippet(new SourceId(1), out var plain));
        Assert.Equal(1000, plain.Length);
        Assert.True(run.TryGetSnippet(new SourceId(2), out var paired));
        Assert.Equal(new string('s', 999), paired);
    }

    [Fact]
    public void A_negative_or_zero_page_limit_keeps_nothing_and_does_not_throw()
    {
        var run = WithMaxPageCharacters(-5);
        Assert.Equal(string.Empty, run.StorePage(new SourceId(1), "text"));
    }

    [Fact]
    public void The_budget_is_the_requests_budget()
    {
        var budget = new ResearchBudget { MaxPages = 3 };
        Assert.Same(budget, Make(TimeProvider.System, budget).Budget);
    }

    [Fact]
    public void The_workflow_event_carries_its_run_event()
    {
        var e = new RunFinished(Gannet.Core.Domain.RunStatus.Completed, null);
        var wrapped = new GannetWorkflowEvent(e);
        Assert.Same(e, wrapped.RunEvent);
        Assert.Same(e, wrapped.Data);
    }
}
