using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Workflow;
using Gannet.TestSupport;

namespace Gannet.Research.Tests.Workflow;

public class SearchSessionTests
{
    private static (SearchSession Session, List<RunEvent> Events) Create(Harness h, ResearchState? state = null, RunContext? context = null)
    {
        var events = new List<RunEvent>();
        var session = h.Session(state, context, e => { lock (events) { events.Add(e); } return ValueTask.CompletedTask; });
        return (session, events);
    }

    [Theory]
    [InlineData(6, 0, 0, 1, 3)]   // the default: 6 pages over rounds 0 and 1 gives 3 ...
    [InlineData(6, 3, 1, 1, 3)]   // ... and then 3
    [InlineData(7, 0, 0, 1, 3)]   // 7 pages over 2 rounds gives 3 ...
    [InlineData(7, 3, 1, 1, 4)]   // ... and then the rest, 4
    [InlineData(6, 1, 1, 1, 5)]   // a round that read 1 of its 3 leaves the next round 5
    [InlineData(6, 0, 0, 2, 2)]   // 6 pages over 3 rounds
    [InlineData(6, 4, 2, 2, 2)]   // the last round takes what is left
    [InlineData(6, 5, 0, 1, 1)]   // never more than the run has left
    [InlineData(6, 6, 0, 1, 0)]
    [InlineData(0, 0, 0, 1, 0)]   // no page budget gives no share
    [InlineData(1, 0, 0, 3, 1)]   // at least one page while the budget lasts
    public void A_round_gets_an_even_share_of_the_pages_left_so_unused_pages_roll_forward(int maxPages, int pagesRead, int round, int maxRounds, int expected)
    {
        using var h = new Harness(rounds: maxRounds);
        var budget = h.Context.Request.Budget with { MaxPages = maxPages };
        var (session, _) = Create(h, h.Initial with { PagesRead = pagesRead, Round = round }, Rebuild(h.Context, budget: budget));
        Assert.Equal(expected, session.RoundPageShare(round, maxRounds));
    }

    [Fact]
    public async Task A_page_limit_for_the_step_stops_reads_and_shows_in_pages_left()
    {
        using var h = new Harness(search: _ => [.. Enumerable.Range(1, 5).Select(i => ScriptedResearch.Hit($"https://a.example/{i}", $"P{i}"))]);
        var budget = h.Context.Request.Budget with { ResultsPerSearch = 5 };
        var (session, _) = Create(h, h.Initial with { PagesRead = 1 }, Rebuild(h.Context, budget: budget));
        session.LimitPagesThisStep(2);
        await session.SearchAsync("q", null, CancellationToken.None);
        Assert.Equal(2, session.PagesLeft);

        await session.ReadAsync(new SourceId(1), CancellationToken.None);
        await session.ReadAsync(new SourceId(2), CancellationToken.None);
        var spent = await Assert.ThrowsAsync<BudgetSpentException>(() => session.ReadAsync(new SourceId(3), CancellationToken.None));

        Assert.Equal("pages", spent.What);
        Assert.Equal(0, session.PagesLeft);
        Assert.Equal(3, session.ApplyTo(h.Initial).PagesRead);   // the run still has 3 left for other rounds
    }

    [Fact]
    public async Task Sources_get_ids_in_order_and_duplicates_keep_their_first_id()
    {
        using var h = new Harness();
        var (session, events) = Create(h);

        var first = await session.SearchAsync("gannet diving", "start", CancellationToken.None);
        var second = await session.SearchAsync("gannet colonies", null, CancellationToken.None);

        Assert.Equal(["S1", "S2"], first.Select(s => s.Id.ToString()));
        Assert.Equal(["S3", "S1"], second.Select(s => s.Id.ToString()));
        Assert.Equal(3, session.Sources.Count);
        Assert.True(h.Context.TryGetSnippet(new SourceId(1), out var snippet));
        Assert.StartsWith("Snippet for Diving.", snippet, StringComparison.Ordinal);
        Assert.Contains(events, e => e is SearchStarted { Query: "gannet diving", Reason: "start" });
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task The_same_page_twice_in_one_search_is_returned_once()
    {
        using var h = new Harness(search: _ => [ScriptedResearch.Hit("https://a.example/x", "A"), ScriptedResearch.Hit("https://www.a.example/x/?utm_source=q", "A again")]);
        var (session, events) = Create(h);

        var found = await session.SearchAsync("q", null, CancellationToken.None);

        Assert.Equal(["S1"], found.Select(s => s.Id.ToString()));
        Assert.Single(events.OfType<SearchResults>().Single().Sources);
    }

    [Fact]
    public async Task Results_are_cut_to_the_budget_and_unsafe_urls_are_skipped()
    {
        // This service ignores the limit it is given, as a careless one might.
        var search = new GatedSearch(_ => Task.FromResult<IReadOnlyList<SearchHit>>(
        [
            ScriptedResearch.Hit("javascript:alert(1)", "Script"),
            ScriptedResearch.Hit("file:///etc/passwd", "File"),
            ScriptedResearch.Hit("https://a.example/1", "One"),
            ScriptedResearch.Hit("https://a.example/2", "Two"),
            ScriptedResearch.Hit("https://a.example/3", "Three"),
        ]));
        using var h = new Harness();
        var (session, _) = Create(h, context: Rebuild(h.Context, search: search));

        var found = await session.SearchAsync("q", null, CancellationToken.None);

        // ResultsPerSearch is 2; the unsafe schemes do not use up a place.
        Assert.Equal(["https://a.example/1", "https://a.example/2"], found.Select(s => s.Url.ToString()));
    }

    [Fact]
    public async Task Titles_are_one_line_and_an_empty_title_becomes_the_host()
    {
        using var h = new Harness(search: _ => [ScriptedResearch.Hit("https://a.example/1", "Two\nlines‮ here"), ScriptedResearch.Hit("https://b.example/2", "  ")]);
        var (session, _) = Create(h);

        var found = await session.SearchAsync("q", null, CancellationToken.None);

        Assert.Equal("Two lines here", found[0].Title);
        Assert.Equal("b.example", found[1].Title);
    }

    [Fact]
    public async Task Search_budget_is_per_round()
    {
        using var h = new Harness();
        var (session, _) = Create(h);
        for (var i = 0; i < 3; i++)
        {
            await session.SearchAsync("gannet diving", null, CancellationToken.None);
        }

        Assert.Equal(0, session.SearchesLeft);
        var spent = await Assert.ThrowsAsync<BudgetSpentException>(() => session.SearchAsync("gannet diving", null, CancellationToken.None));
        Assert.Equal("searches", spent.What);
        Assert.Equal(3, h.Search.Queries.Count);
    }

    [Fact]
    public async Task Reading_stores_text_in_memory_and_marks_the_source()
    {
        using var h = new Harness();
        var (session, events) = Create(h);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var read = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        var again = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        var state = session.ApplyTo(h.Initial);

        Assert.True(read.Ok);
        Assert.Equal(1, h.Reader.Calls);              // a second read is served from memory
        Assert.True(again.Ok);
        Assert.Equal(read.Text, again.Text);
        Assert.True(h.Context.TryGetPage(new SourceId(1), out var page));
        Assert.Contains("Text of https://a.example/dive", page, StringComparison.Ordinal);
        Assert.True(state.Sources.Single(s => s.Id == new SourceId(1)).PageRead);
        Assert.Equal(1, state.PagesRead);
        Assert.Single(events.OfType<PageRead>());
        Assert.Contains(events, e => e is PageRead { Reader: "builtin" });
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Stored_page_text_is_cut_to_the_page_limit_and_the_event_counts_what_was_kept()
    {
        using var h = new Harness();
        var small = Rebuild(h.Context, maxPageCharacters: 40);
        var (session, events) = Create(h, context: small);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var read = await session.ReadAsync(new SourceId(1), CancellationToken.None);

        Assert.True(small.TryGetPage(new SourceId(1), out var page));
        Assert.True(page.Length <= 40);
        Assert.Equal(page, read.Text);
        Assert.Equal(page.Length, events.OfType<PageRead>().Single().Characters);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task Unknown_source_and_spent_page_budget_are_typed()
    {
        using var h = new Harness();
        var (session, _) = Create(h, h.Initial with { PagesRead = 6 });
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        await Assert.ThrowsAsync<UnknownSourceException>(() => session.ReadAsync(new SourceId(42), CancellationToken.None));
        var spent = await Assert.ThrowsAsync<BudgetSpentException>(() => session.ReadAsync(new SourceId(1), CancellationToken.None));
        Assert.Equal("pages", spent.What);
        Assert.Equal(0, h.Reader.Calls);
        Assert.Equal(0, session.PagesLeft);
    }

    [Fact]
    public async Task A_source_found_again_with_page_text_counts_as_read_and_keeps_its_id()
    {
        const string url = "https://t.example/page";
        using var h = new Harness(search: q => q == "first"
            ? [ScriptedResearch.Hit(url, "Snippet only")]
            : [new SearchHit("With text", new Uri(url), "s", $"{ScriptedResearch.PageSentinel} Full text from the search service.")]);
        var (session, events) = Create(h);

        await session.SearchAsync("first", null, CancellationToken.None);
        Assert.False(session.Sources.Single().PageRead);
        var again = await session.SearchAsync("second", null, CancellationToken.None);
        var state = session.ApplyTo(h.Initial);

        var source = Assert.Single(state.Sources);
        Assert.Equal(new SourceId(1), source.Id);
        Assert.True(source.PageRead);
        Assert.Equal("fake", source.Reader);
        Assert.True(Assert.Single(again).PageRead);
        Assert.True(h.Context.TryGetPage(new SourceId(1), out var text));
        Assert.Contains("Full text from the search service.", text, StringComparison.Ordinal);
        Assert.Equal(0, state.PagesRead);
        Assert.Equal(0, h.Reader.Calls);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Results_with_page_text_count_as_read_without_using_the_page_budget()
    {
        using var h = new Harness(search: q => [new SearchHit("With text", new Uri("https://t.example/"), "s", $"{ScriptedResearch.PageSentinel} Full text from the search service.")]);
        var (session, events) = Create(h);
        await session.SearchAsync("q", null, CancellationToken.None);
        var state = session.ApplyTo(h.Initial);
        var read = await session.ReadAsync(new SourceId(1), CancellationToken.None);

        Assert.True(state.Sources[0].PageRead);
        Assert.Equal("fake", state.Sources[0].Reader);
        Assert.Equal(0, state.PagesRead);
        Assert.Equal(0, h.Reader.Calls);
        Assert.Equal(6, session.PagesLeft);
        Assert.True(read.Ok);
        Assert.Equal($"{ScriptedResearch.PageSentinel} Full text from the search service.", read.Text);
        Assert.Equal("fake", read.Reader);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Page_text_from_a_search_result_is_cut_to_the_page_limit()
    {
        using var h = new Harness(search: q => [new SearchHit("Long", new Uri("https://t.example/"), "s", ScriptedResearch.PageSentinel + new string('y', 500))]);
        var small = Rebuild(h.Context, maxPageCharacters: 100);
        var (session, events) = Create(h, context: small);
        await session.SearchAsync("q", null, CancellationToken.None);

        Assert.True(small.TryGetPage(new SourceId(1), out var page));
        Assert.Equal(100, page.Length);
        Assert.StartsWith(ScriptedResearch.PageSentinel, page, StringComparison.Ordinal);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task A_failed_read_is_a_result_and_events_not_an_exception_and_still_uses_the_budget()
    {
        using var h = new Harness();
        var failing = Rebuild(h.Context, readers: new ReaderChain([new FakePageReader("builtin", _ => throw new ChallengeDetectedException("builtin", "The site asked for a human check."))]));
        var (session, events) = Create(h, context: failing);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var read = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        var state = session.ApplyTo(h.Initial);

        Assert.False(read.Ok);
        Assert.Null(read.Text);
        Assert.Equal("builtin: challenge", read.Error);
        Assert.Contains(events, e => e is PageReadFailed { Reader: "builtin", Error: "challenge", Message: "The site asked for a human check." });
        Assert.DoesNotContain(events, e => e is PageRead);
        Assert.False(state.Sources[0].PageRead);
        Assert.Equal(1, state.PagesRead);
        Assert.False(failing.TryGetPage(new SourceId(1), out _));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Failed_search_is_an_event_not_an_exception()
    {
        using var h = new Harness(search: _ => throw new RateLimitedException("Fake", null, "Fake is limiting the request rate (429)."));
        var (session, events) = Create(h);
        var found = await session.SearchAsync("q", null, CancellationToken.None);
        Assert.Empty(found);
        Assert.Contains(events, e => e is SearchFailed { Error: "rate-limited", Message: "Fake is limiting the request rate (429)." });
        Assert.Equal(["q"], session.ApplyTo(h.Initial).SearchesRun);
    }

    [Fact]
    public async Task A_connection_failure_is_a_typed_search_failure_with_fixed_wording()
    {
        using var h = new Harness(search: _ => throw new HttpRequestException("secret detail from the server " + ScriptedResearch.PageSentinel, null, System.Net.HttpStatusCode.BadGateway));
        var (session, events) = Create(h);

        Assert.Empty(await session.SearchAsync("q", null, CancellationToken.None));

        var failed = events.OfType<SearchFailed>().Single();
        Assert.Equal("failed", failed.Error);
        Assert.Equal("The search service could not be reached (502).", failed.Message);
        Harness.AssertNoSentinelInEvents(events);
    }

    [Fact]
    public async Task A_connection_failure_without_a_status_has_no_status_in_its_wording()
    {
        using var h = new Harness(search: _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "secret detail"));
        var (session, events) = Create(h);

        await session.SearchAsync("q", null, CancellationToken.None);

        Assert.Equal("The search service could not be reached.", events.OfType<SearchFailed>().Single().Message);
    }

    [Fact]
    public async Task A_timeout_while_the_caller_is_still_waiting_is_a_search_failure()
    {
        using var h = new Harness(search: _ => throw new TaskCanceledException("the http client timed out"));
        var (session, events) = Create(h);

        var found = await session.SearchAsync("q", null, CancellationToken.None);

        Assert.Empty(found);
        Assert.Contains(events, e => e is SearchFailed { Error: "failed", Message: "Timed out." });
    }

    [Fact]
    public async Task A_typed_error_inside_an_http_exception_keeps_its_kind()
    {
        using var h = new Harness(search: _ => throw new HttpRequestException("x", new QuotaExhaustedException("Fake", "Fake has no credit left.")));
        var (session, events) = Create(h);

        await session.SearchAsync("q", null, CancellationToken.None);

        Assert.Contains(events, e => e is SearchFailed { Error: "quota-exhausted", Message: "Fake has no credit left." });
    }

    [Fact]
    public async Task A_bug_in_a_search_service_is_a_failure_event_that_names_only_the_exception_type()
    {
        using var h = new Harness(search: _ => throw new InvalidOperationException("text with " + ScriptedResearch.PageSentinel));
        var (session, events) = Create(h);

        Assert.Empty(await session.SearchAsync("q", null, CancellationToken.None));

        var failed = events.OfType<SearchFailed>().Single();
        Assert.Equal("failed", failed.Error);
        Assert.Contains("InvalidOperationException", failed.Message, StringComparison.Ordinal);
        Harness.AssertNoSentinelInEvents(events);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed_as_a_search_failure()
    {
        using var cts = new CancellationTokenSource();
        using var h = new Harness(search: _ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        var (session, events) = Create(h);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SearchAsync("q", null, cts.Token));
        Assert.DoesNotContain(events, e => e is SearchFailed);
    }

    [Fact]
    public async Task Ids_carry_on_from_a_state_that_already_holds_sources()
    {
        using var h = new Harness();
        var earlier = new Source(new SourceId(7), new Uri("https://a.example/dive"), "Earlier", "fake", "old", 0);
        var (session, _) = Create(h, h.Initial with { Sources = [earlier] });

        var found = await session.SearchAsync("gannet diving", null, CancellationToken.None);

        Assert.Equal(["S7", "S8"], found.Select(s => s.Id.ToString()));
        Assert.Equal("Earlier", found[0].Title);
    }

    // ---- concurrency: the session is shared by tool calls that run in parallel ----

    [Fact]
    public async Task Two_concurrent_searches_returning_the_same_page_give_one_id()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new CountdownEvent(2);
        var search = new GatedSearch(async _ =>
        {
            entered.Signal();
            await gate.Task;
            return [ScriptedResearch.Hit("https://a.example/same", "Same")];
        });
        using var h = new Harness();
        var context = Rebuild(h.Context, search: search);
        var (session, events) = Create(h, context: context);

        var a = session.SearchAsync("one", null, CancellationToken.None);
        var b = session.SearchAsync("two", null, CancellationToken.None);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(60)));   // both are inside the service before either may finish
        gate.SetResult();
        var results = await Task.WhenAll(a, b);

        Assert.Equal("S1", results[0].Single().Id.ToString());
        Assert.Equal("S1", results[1].Single().Id.ToString());
        Assert.Single(session.Sources);
        Assert.Equal(2, session.ApplyTo(h.Initial).SearchesRun.Count);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task Concurrent_searches_with_different_pages_get_distinct_contiguous_ids()
    {
        var search = new GatedSearch(q => Task.FromResult<IReadOnlyList<SearchHit>>(
            [ScriptedResearch.Hit($"https://a.example/{q}-1", "x"), ScriptedResearch.Hit($"https://a.example/{q}-2", "y")]));
        using var h = new Harness();
        var budget = h.Context.Request.Budget with { MaxSearches = 30, ResultsPerSearch = 2 };
        var context = Rebuild(h.Context, budget: budget, search: search);
        var (session, _) = Create(h, context: context);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => session.SearchAsync($"q{i}", null, CancellationToken.None))));

        Assert.Equal(40, session.Sources.Count);
        Assert.Equal(Enumerable.Range(1, 40), session.Sources.Select(s => s.Id.Number).Order());
        Assert.Equal(40, session.Sources.Select(s => s.Url).Distinct().Count());
    }

    [Fact]
    public async Task The_search_budget_is_never_overspent_under_a_race()
    {
        using var h = new Harness();
        var search = new GatedSearch(_ => Task.FromResult<IReadOnlyList<SearchHit>>([]));
        var context = Rebuild(h.Context, search: search);
        var (session, _) = Create(h, context: context);

        var tasks = Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            try
            {
                await session.SearchAsync($"q{i}", null, CancellationToken.None);
                return true;
            }
            catch (BudgetSpentException)
            {
                return false;
            }
        })).ToList();
        var outcomes = await Task.WhenAll(tasks);

        Assert.Equal(3, outcomes.Count(ok => ok));
        Assert.Equal(3, search.Calls);
        Assert.Equal(3, session.ApplyTo(h.Initial).SearchesRun.Count);
    }

    [Fact]
    public async Task Two_concurrent_reads_of_the_same_source_read_once_and_share_the_result()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GatedReader(async u =>
        {
            entered.TrySetResult();
            await gate.Task;
            return new PageContent(u, "Page", $"{ScriptedResearch.PageSentinel} Text of {u}", "gated");
        });
        using var h = new Harness();
        var context = Rebuild(h.Context, readers: new ReaderChain([reader]));
        var (session, events) = Create(h, context: context);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var first = session.ReadAsync(new SourceId(1), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        // The first read is inside the reader and cannot finish, so this call finds it in flight.
        var second = session.ReadAsync(new SourceId(1), CancellationToken.None);
        Assert.False(second.IsCompleted);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.All(results, r => Assert.True(r.Ok));
        Assert.Equal(results[0].Text, results[1].Text);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(1, session.ApplyTo(h.Initial).PagesRead);
        Assert.Single(events.OfType<PageRead>());
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task A_second_read_waits_for_a_failing_first_read_and_shares_its_result()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GatedReader(async _ =>
        {
            entered.TrySetResult();
            await gate.Task;
            throw new ServiceFailedException("gated", "The reader failed.");
        });
        using var h = new Harness();
        var context = Rebuild(h.Context, readers: new ReaderChain([reader]));
        var (session, events) = Create(h, context: context);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var first = session.ReadAsync(new SourceId(1), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = session.ReadAsync(new SourceId(1), CancellationToken.None);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.All(results, r => Assert.False(r.Ok));
        Assert.Equal(1, reader.Calls);
        Assert.Equal(1, session.ApplyTo(h.Initial).PagesRead);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task Reads_that_are_in_flight_hold_their_page_budget()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GatedReader(async u =>
        {
            await gate.Task;
            return new PageContent(u, "Page", $"{ScriptedResearch.PageSentinel} Text of {u}", "gated");
        });
        using var h = new Harness(search: _ => [.. Enumerable.Range(1, 5).Select(i => ScriptedResearch.Hit($"https://a.example/{i}", $"P{i}"))]);
        var budget = h.Context.Request.Budget with { ResultsPerSearch = 5, MaxPages = 2 };
        var context = Rebuild(h.Context, budget: budget, readers: new ReaderChain([reader]));
        var (session, events) = Create(h, context: context);
        await session.SearchAsync("q", null, CancellationToken.None);

        // Each call runs as far as the reader before returning, so the third finds the budget already held.
        var reads = Enumerable.Range(1, 5).Select(i => session.ReadAsync(new SourceId(i), CancellationToken.None)).ToList();
        Assert.Equal(2, reader.Calls);
        Assert.Equal(3, reads.Count(r => r.IsFaulted));
        gate.SetResult();
        var outcomes = await Task.WhenAll(reads.Select(async r =>
        {
            try
            {
                return (await r).Ok;
            }
            catch (BudgetSpentException)
            {
                return false;
            }
        }));

        Assert.Equal(2, outcomes.Count(ok => ok));
        Assert.Equal(2, reader.Calls);
        Assert.Equal(2, session.ApplyTo(h.Initial).PagesRead);
        Assert.Equal(0, session.PagesLeft);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task The_page_budget_is_never_overspent_under_a_race()
    {
        using var h = new Harness();
        var budget = h.Context.Request.Budget with { MaxSearches = 30, ResultsPerSearch = 1, MaxPages = 5 };
        var many = new GatedSearch(q => Task.FromResult<IReadOnlyList<SearchHit>>([ScriptedResearch.Hit($"https://a.example/{q}", q)]));
        var context = Rebuild(h.Context, budget: budget, search: many, readers: new ReaderChain([h.Reader]));
        var (session, events) = Create(h, context: context);
        for (var i = 0; i < 20; i++)
        {
            await session.SearchAsync($"p{i}", null, CancellationToken.None);
        }

        var tasks = session.Sources.Select(s => Task.Run(async () =>
        {
            try
            {
                return (await session.ReadAsync(s.Id, CancellationToken.None)).Ok;
            }
            catch (BudgetSpentException)
            {
                return false;
            }
        })).ToList();
        var outcomes = await Task.WhenAll(tasks);

        Assert.Equal(5, outcomes.Count(ok => ok));
        Assert.Equal(5, h.Reader.Calls);
        Assert.Equal(5, session.ApplyTo(h.Initial).PagesRead);
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    // ---- resume: a state that says a page was read, with no text in memory ----

    private static Source Read(int number, string url) =>
        new(new SourceId(number), new Uri(url), "Earlier", "fake", "old", 0) { PageRead = true, Reader = "builtin" };

    [Fact]
    public async Task A_resumed_read_of_a_page_already_paid_for_is_free_and_then_cached()
    {
        using var h = new Harness();
        var (session, events) = Create(h, h.Initial with { Sources = [Read(1, "https://a.example/dive")], PagesRead = 1 });

        var first = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        var again = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        var state = session.ApplyTo(h.Initial with { PagesRead = 1 });

        Assert.True(first.Ok);
        Assert.True(again.Ok);
        Assert.Equal(1, h.Reader.Calls);
        Assert.Equal(1, state.PagesRead);
        Assert.Equal(5, session.PagesLeft);
        Assert.Equal("builtin", again.Reader);
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task A_resumed_read_works_even_when_the_page_budget_is_spent()
    {
        using var h = new Harness();
        var (session, _) = Create(h, h.Initial with { Sources = [Read(1, "https://a.example/dive")], PagesRead = 6 });

        var read = await session.ReadAsync(new SourceId(1), CancellationToken.None);

        Assert.True(read.Ok);
        Assert.Equal(6, session.ApplyTo(h.Initial).PagesRead);
    }

    [Fact]
    public async Task A_resumed_read_that_fails_gets_only_one_free_try()
    {
        using var h = new Harness();
        var failing = Rebuild(h.Context, readers: new ReaderChain([new FakePageReader("builtin", _ => throw new ChallengeDetectedException("builtin", "The site asked for a human check."))]));
        var (session, _) = Create(h, h.Initial with { Sources = [Read(1, "https://a.example/dive")], PagesRead = 5 }, failing);

        var free = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        Assert.False(free.Ok);
        Assert.Equal(5, session.ApplyTo(h.Initial).PagesRead);

        var paid = await session.ReadAsync(new SourceId(1), CancellationToken.None);
        Assert.False(paid.Ok);
        Assert.Equal(6, session.ApplyTo(h.Initial).PagesRead);
        await Assert.ThrowsAsync<BudgetSpentException>(() => session.ReadAsync(new SourceId(1), CancellationToken.None));
    }

    // ---- cancellation and failure of a shared read ----

    [Fact]
    public async Task A_cancelled_read_returns_its_page_to_the_budget()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GatedReader(async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        });
        using var h = new Harness();
        var (session, events) = Create(h, context: Rebuild(h.Context, readers: new ReaderChain([reader])));
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var read = session.ReadAsync(new SourceId(1), cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(5, session.PagesLeft);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);

        Assert.Equal(6, session.PagesLeft);
        Assert.Equal(0, session.ApplyTo(h.Initial).PagesRead);
        Assert.DoesNotContain(events, e => e is PageReadFailed);
    }

    [Fact]
    public async Task A_waiting_read_whose_own_token_is_live_retries_when_the_first_read_is_cancelled()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var reader = new GatedReader(async (u, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new PageContent(u, "Page", $"{ScriptedResearch.PageSentinel} Text of {u}", "gated");
        });
        using var h = new Harness();
        var (session, events) = Create(h, context: Rebuild(h.Context, readers: new ReaderChain([reader])));
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var first = session.ReadAsync(new SourceId(1), cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = session.ReadAsync(new SourceId(1), CancellationToken.None);   // finds the first in flight
        Assert.False(second.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var result = await second;

        Assert.True(result.Ok);
        Assert.Equal(2, reader.Calls);
        Assert.Equal(1, session.ApplyTo(h.Initial).PagesRead);   // the cancelled read gave its page back; the retry took one
        Harness.AssertNoSentinelSaved(events, session.ApplyTo(h.Initial));
    }

    [Fact]
    public async Task A_waiting_read_whose_own_token_is_cancelled_stops_waiting_and_leaves_the_first_read_alone()
    {
        using var cts = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GatedReader(async u =>
        {
            entered.TrySetResult();
            await gate.Task;
            return new PageContent(u, "Page", $"{ScriptedResearch.PageSentinel} Text of {u}", "gated");
        });
        using var h = new Harness();
        var (session, _) = Create(h, context: Rebuild(h.Context, readers: new ReaderChain([reader])));
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var first = session.ReadAsync(new SourceId(1), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = session.ReadAsync(new SourceId(1), cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        gate.SetResult();

        Assert.True((await first).Ok);
        Assert.Equal(1, reader.Calls);
    }

    [Fact]
    public async Task An_unexpected_failure_of_a_shared_read_reaches_the_waiting_read_and_a_later_read_can_retry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var h = new Harness();
        var fail = true;
        var events = new List<RunEvent>();
        var reader = new GatedReader(async u =>
        {
            entered.TrySetResult();
            await gate.Task;
            return new PageContent(u, "Page", $"{ScriptedResearch.PageSentinel} Text of {u}", "gated");
        });
        var session = h.Session(context: Rebuild(h.Context, readers: new ReaderChain([reader])), emit: e =>
        {
            if (e is PageRead && fail)
            {
                throw new InvalidOperationException("event sink failed");
            }

            lock (events)
            {
                events.Add(e);
            }

            return ValueTask.CompletedTask;
        });
        await session.SearchAsync("gannet diving", null, CancellationToken.None);

        var first = session.ReadAsync(new SourceId(1), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = session.ReadAsync(new SourceId(1), CancellationToken.None);
        gate.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        fail = false;
        // The page was stored before the event failed, so a later read is served from memory.
        Assert.True((await session.ReadAsync(new SourceId(1), CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task A_failed_shared_read_leaves_no_unobserved_task_exception()
    {
        const string marker = "unobserved-check-9d2f";
        var unobserved = new List<string>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            lock (unobserved)
            {
                unobserved.AddRange(e.Exception.InnerExceptions.Select(x => x.Message));
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await FailOneReadAsync(marker);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            lock (unobserved)
            {
                Assert.DoesNotContain(marker, unobserved);
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task FailOneReadAsync(string marker)
    {
        using var h = new Harness();
        var session = h.Session(emit: e => e is PageRead ? throw new InvalidOperationException(marker) : ValueTask.CompletedTask);
        await session.SearchAsync("gannet diving", null, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync(new SourceId(1), CancellationToken.None));
    }

    [Fact]
    public async Task A_cached_read_never_sees_a_source_without_its_reader()
    {
        // The page text and the source's reader are set together, so a read that finds the text also finds the reader.
        using var h = new Harness();
        var budget = h.Context.Request.Budget with { MaxSearches = 30, ResultsPerSearch = 1, MaxPages = 40 };
        var many = new GatedSearch(q => Task.FromResult<IReadOnlyList<SearchHit>>([ScriptedResearch.Hit($"https://a.example/{q}", q)]));
        var (session, _) = Create(h, context: Rebuild(h.Context, budget: budget, search: many));
        for (var i = 0; i < 30; i++)
        {
            await session.SearchAsync($"p{i}", null, CancellationToken.None);
        }

        var bad = 0;
        var done = false;
        var pollers = Enumerable.Range(0, 3).Select(n => Task.Run(async () =>
        {
            while (!Volatile.Read(ref done))
            {
                foreach (var source in session.Sources)
                {
                    var seen = await session.ReadAsync(source.Id, CancellationToken.None);
                    if (seen.Ok && seen.Reader is null)
                    {
                        Interlocked.Increment(ref bad);
                    }
                }
            }
        })).ToList();
        await Task.WhenAll(session.Sources.Select(s => Task.Run(() => session.ReadAsync(s.Id, CancellationToken.None))));
        Volatile.Write(ref done, true);
        await Task.WhenAll(pollers);

        Assert.Equal(0, bad);
    }

    /// <summary>A copy of a context with something changed. RunContext has a private page store, so this builds a fresh one.</summary>
    internal static RunContext Rebuild(RunContext source, ResearchBudget? budget = null, int? maxPageCharacters = null, ISearchProvider? search = null, ReaderChain? readers = null, ModelHandle? fast = null, int? concurrency = null, ModelHandle? main = null) =>
        new()
        {
            RunId = source.RunId,
            Request = budget is null ? source.Request : source.Request with { Budget = budget },
            Main = main ?? source.Main,
            Fast = fast ?? source.Fast,
            Search = search ?? source.Search,
            Readers = readers ?? source.Readers,
            Credibility = source.Credibility,
            Prompts = source.Prompts,
            CitationStyle = source.CitationStyle,
            Time = source.Time,
            MaxPageCharacters = maxPageCharacters ?? source.MaxPageCharacters,
            Concurrency = concurrency ?? source.Concurrency,
        };
}

/// <summary>A search service whose answer is an async function, so a test can hold a call open on a gate.</summary>
internal sealed class GatedSearch(Func<string, Task<IReadOnlyList<SearchHit>>> search) : ISearchProvider
{
    private int calls;

    public int Calls => Volatile.Read(ref calls);

    public string Name => "fake";

    public string Type => "fake";

    public string DisplayName => "fake";

    public ServiceTerms Terms => new(true, "test");

    public bool ReturnsPageContent => false;

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        return search(query);
    }
}

/// <summary>A page reader whose answer is an async function, so a test can hold a call open on a gate.</summary>
internal sealed class GatedReader(Func<Uri, CancellationToken, Task<PageContent>> read) : IPageReader
{
    private int calls;

    public GatedReader(Func<Uri, Task<PageContent>> read)
        : this((u, _) => read(u))
    {
    }

    public int Calls => Volatile.Read(ref calls);

    public string Name => "gated";

    public string Type => "gated";

    public string DisplayName => "gated";

    public ServiceTerms Terms => new(true, "test");

    public Task<PageContent> ReadAsync(Uri url, int maxCharacters, CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        return read(url, ct);
    }
}
