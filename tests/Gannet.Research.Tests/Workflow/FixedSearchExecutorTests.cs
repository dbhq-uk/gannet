using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;

namespace Gannet.Research.Tests.Workflow;

public class FixedSearchExecutorTests
{
    [Fact]
    public async Task Runs_the_pending_queries_and_reads_up_to_the_round_quota()
    {
        using var h = new Harness(rounds: 1);
        var planned = (await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial)).Output;

        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), planned);

        Assert.Equal(["gannet diving", "gannet colonies"], state.SearchesRun);
        Assert.Equal(3, state.Sources.Count);
        Assert.Equal(3, state.PagesRead);            // MaxPages 6 / (MaxRounds 1 + 1) = 3 this round
        Assert.Equal(3, h.Reader.Calls);
        Assert.Empty(state.PendingQueries);
        Assert.False(state.SearchAgain);
        Assert.Equal(2, events.Count(e => e is SearchResults));
        Assert.All(state.Sources, s => Assert.True(s.PageRead));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Reads_the_first_results_in_search_order_when_the_quota_is_smaller_than_the_results()
    {
        using var h = new Harness(rounds: 2);   // quota = 6 / 3 = 2
        var planned = (await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial)).Output;

        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), planned);

        Assert.Equal(2, state.PagesRead);
        Assert.Equal(["S1", "S2"], state.Sources.Where(s => s.PageRead).Select(s => s.Id.ToString()));
        Assert.False(state.Sources.Single(s => s.Id == new SourceId(3)).PageRead);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task The_quota_is_at_least_one_page_and_never_more_than_the_pages_left()
    {
        using var h = new Harness(rounds: 3);
        var tight = h.Initial with
        {
            PendingQueries = [new PlannedQuery("gannet diving", "diving")],
            PagesRead = 5,    // one page left of 6; the quota is 6 / 4 = 1
        };
        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), tight);
        Assert.Equal(6, state.PagesRead);
        Assert.Equal(1, h.Reader.Calls);

        var spent = h.Initial with { PendingQueries = [new PlannedQuery("gannet colonies", "nesting")], PagesRead = 6 };
        var (after, afterEvents) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), spent);
        Assert.Equal(6, after.PagesRead);
        Assert.Equal(1, h.Reader.Calls);
        Harness.AssertNoSentinelSaved(events, state);
        Harness.AssertNoSentinelSaved(afterEvents, after);
    }

    [Fact]
    public async Task Runs_at_most_the_search_budget_of_queries()
    {
        using var h = new Harness();
        var many = h.Initial with { PendingQueries = [.. Enumerable.Range(1, 5).Select(i => new PlannedQuery($"query {i}", "p"))] };

        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), many);

        Assert.Equal(["query 1", "query 2", "query 3"], state.SearchesRun);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Only_pages_found_this_round_are_read_and_old_ids_stay()
    {
        using var h = new Harness(rounds: 1);
        var first = (await h.RunStepAsync(new FixedSearchExecutor(h.Context), h.Initial with { PendingQueries = [new PlannedQuery("gannet diving", "d")] })).Output;
        Assert.Equal(2, first.PagesRead);

        var (second, events) = await h.RunStepAsync(
            new FixedSearchExecutor(h.Context),
            first with { Round = 1, PendingQueries = [new PlannedQuery("gannet colonies", "c"), new PlannedQuery("gannet nesting sites", "n")] });

        Assert.Equal(["S1", "S2", "S3", "S4"], second.Sources.Select(s => s.Id.ToString()));
        Assert.Equal(4, second.PagesRead);            // 2 earlier + the 2 new pages; S1 is found again but not read again
        Assert.Equal(4, h.Reader.Calls);
        Assert.Equal(0, second.Sources.Single(s => s.Id == new SourceId(1)).Round);
        Assert.Equal(1, second.Sources.Single(s => s.Id == new SourceId(3)).Round);
        Harness.AssertNoSentinelSaved(events, second);
    }

    [Fact]
    public async Task Results_that_carry_page_text_are_not_read_again_and_do_not_use_the_quota()
    {
        using var h = new Harness(search: _ => [new SearchHit("With text", new Uri("https://t.example/"), "s", $"Full text {ScriptedResearch.PageSentinel}"), ScriptedResearch.Hit("https://a.example/1", "Plain")]);
        var pending = h.Initial with { PendingQueries = [new PlannedQuery("q", "p")] };

        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(h.Context), pending);

        Assert.Equal(1, h.Reader.Calls);
        Assert.Equal(1, state.PagesRead);
        Assert.All(state.Sources, s => Assert.True(s.PageRead));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task A_failing_search_and_failing_readers_end_the_step_with_events_not_an_exception()
    {
        using var h = new Harness(search: q => q == "bad" ? throw new AuthRequiredException("Fake", "Fake needs a key.") : ScriptedResearch.DefaultSearch(q));
        var failing = SearchSessionTests.Rebuild(h.Context, readers: new ReaderChain([new FakePageReader("builtin", _ => throw new ChallengeDetectedException("builtin", "The site asked for a human check."))]));
        var pending = h.Initial with { PendingQueries = [new PlannedQuery("bad", "p"), new PlannedQuery("gannet diving", "d")] };

        var (state, events) = await h.RunStepAsync(new FixedSearchExecutor(failing), pending);

        Assert.Equal(["bad", "gannet diving"], state.SearchesRun);
        Assert.Equal(2, state.Sources.Count);
        Assert.Contains(events, e => e is SearchFailed { Query: "bad", Error: "auth-required" });
        Assert.Equal(2, events.Count(e => e is PageReadFailed));
        Assert.Empty(state.PendingQueries);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public void The_executor_id_is_fixed()
    {
        using var h = new Harness();
        Assert.Equal("fixed-search", new FixedSearchExecutor(h.Context).Id);
    }
}
