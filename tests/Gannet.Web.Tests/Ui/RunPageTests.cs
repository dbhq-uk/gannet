using Bunit;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Web.Components.Pages;
using Microsoft.JSInterop;

namespace Gannet.Web.Tests.Ui;

public class RunPageTests : UiTestContext
{
    private const string Id = "r_abcdefghijkm";
    private const string Report = "# How do gannets dive?\n\nThis report draws on 1 sources across 1 sections.\n\n## Research objectives\n\n1. O\n\n## Diving\n\nThey dive [1].\n\n## References\n\n1. One. (n.d.). Retrieved from https://one.example/\n";
    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(10);

    private void Finished()
    {
        var url = new Uri("https://one.example/");
        var run = FakeRunService.Record(Id, RunStatus.Completed, report: Report) with
        {
            References = [new Reference(1, new SourceId(1), url, "One", "One. (n.d.). Retrieved from https://one.example/")],
            Sources = [new Source(new SourceId(1), url, "One", "fake", "q", 0) { Score = new SourceScore(78, CredibilityLevel.High, ["HTTPS", "known publisher"]), Included = true, PageRead = true, Reader = "builtin" }],
            CitationCoverage = 1.0,
            Usage = new UsageTotals(7, 12000, 3000),
            StartedAt = new DateTimeOffset(2026, 10, 19, 9, 0, 0, TimeSpan.Zero),
            FinishedAt = new DateTimeOffset(2026, 10, 19, 9, 3, 12, TimeSpan.Zero),
        };
        Runs.Runs[run.Id] = run;
        Runs.Events[run.Id] =
        [
            new ChatEntry("plan#2", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Input, "Question: How do gannets dive?"),
            new PlanReady(new ResearchPlan("T", ["O"], [new PlannedQuery("q", "p")], ["Diving"])),
            new SearchStarted(0, "q", null),
            new ChatEntry("search-0#3", ChatLane.Search, "search-0", "Search", ChatEntryKind.ToolCall, "search(\"q\", \"\")"),
            new SearchResults(0, "q", [new SourceRef(new SourceId(1), "One", url)]),
            new SourceScored(new SourceId(1), 78, CredibilityLevel.High, true, ["HTTPS", "known publisher"]),
            new ReportReady(1.0, 1),
            new RunFinished(RunStatus.Completed, null),
        ];
    }

    private IRenderedComponent<RunPage> RenderRun() => Render<RunPage>(p => p.Add(x => x.Id, Id));

    [Fact]
    public void A_finished_run_shows_its_timeline_and_its_report_with_linked_citations()
    {
        Finished();
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal));
        var cite = page.Find(".report a.cite");
        Assert.Equal("#ref-1", cite.GetAttribute("href"));
        Assert.Equal("Reference 1: One", cite.GetAttribute("aria-label"));
        Assert.NotNull(page.Find(".references #ref-1"));
        Assert.Contains("100%", page.Find(".coverage").TextContent, StringComparison.Ordinal);
        Assert.Equal("/runs/r_abcdefghijkm/export?format=html&download=true", page.Find("a.export-html").GetAttribute("href"));
        Assert.Empty(page.FindAll("button.cancel"));
    }

    [Fact]
    public void A_finished_run_says_when_it_finished_with_an_ordinal_date()
    {
        Finished();
        var page = RenderRun();

        Assert.Contains("19th October 2026", page.Find(".run-header .status").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_running_run_can_be_cancelled()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();

        page.Find("button.cancel").Click();

        Assert.Equal([Id], Runs.Cancelled);
    }

    [Fact]
    public void A_failed_run_offers_resume_and_shows_the_reason()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Failed) with { Error = "The run stopped at plan: The plan has no search queries. Try rewording the question." };
        var page = RenderRun();

        var banner = page.Find("[role=alert]").TextContent;
        Assert.Contains("The run stopped while planning. The plan has no search queries. Try rewording the question.", banner, StringComparison.Ordinal);
        Assert.DoesNotContain("stopped at", banner, StringComparison.Ordinal);
        page.Find("button.resume").Click();
        Assert.Equal([Id], Runs.Resumed);
    }

    [Theory]
    [InlineData("The run stopped at gap-check: Only 0 usable sources were found; at least 2 are needed. Try a broader question.", "The run stopped while checking for gaps. No usable sources were found; at least 2 are needed. Try a broader question.")]
    [InlineData("The run failed (NullReferenceException).", "The run failed for a reason gannet did not expect. Resume it to try again. If it fails again, look in the gannet log.")]
    public void A_failed_runs_banner_is_plain_english_never_an_engine_message(string saved, string shown)
    {
        Assert.Equal(shown, Gannet.Web.Components.Run.RunText.FailureText(saved));
    }

    [Fact]
    public void Another_owners_run_looks_like_no_run()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Completed, owner: "someone-else");
        var page = RenderRun();
        Assert.Contains("There is no run here.", page.Markup, StringComparison.Ordinal);
        Assert.Equal(0, Runs.OpenWatchers);
    }

    [Fact]
    public void A_missing_run_says_the_same()
    {
        var page = RenderRun();
        Assert.Contains("There is no run here.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_output_cannot_inject_markup_into_the_report()
    {
        Finished();
        Runs.Runs[Id] = Runs.Runs[Id] with { ReportMarkdown = Report.Replace("They dive [1].", "They dive [1]. <script>alert(1)</script> <img src=x onerror=alert(1)>", StringComparison.Ordinal) };
        var page = RenderRun();
        Assert.Empty(page.FindAll(".report script"));
        Assert.Empty(page.FindAll(".report img"));
    }

    [Fact]
    public void A_number_that_is_not_a_reference_is_not_linked()
    {
        Finished();
        Runs.Runs[Id] = Runs.Runs[Id] with { ReportMarkdown = Report.Replace("They dive [1].", "They dive [1] and [7].", StringComparison.Ordinal) };
        var page = RenderRun();

        Assert.Single(page.FindAll(".report a.cite"));
    }

    [Fact]
    public void The_page_has_a_search_strip_and_four_chat_columns()
    {
        Finished();
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.NotNull(page.Find(".search-strip")));
        Assert.Equal(4, page.FindAll(".chat-columns .lane").Count);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".lane-plan .chat")));
        Assert.NotEmpty(page.FindAll(".lane-search .chat"));
        Assert.Empty(page.FindAll(".chat-columns pre script"));
    }

    [Fact]
    public void The_report_has_a_gutter_note_beside_each_paragraph_with_the_sources_it_cites()
    {
        Finished();
        var page = RenderRun();

        var note = page.Find(".report .gnote").TextContent;
        Assert.Contains("[1]", note, StringComparison.Ordinal);
        Assert.Contains("One", note, StringComparison.Ordinal);
        Assert.Contains("78", note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_gutter_note_entry_holds_no_url_and_no_rules_and_names_its_whole_title()
    {
        Finished();
        var page = RenderRun();

        var entry = page.Find(".report .gnote .ni");
        Assert.DoesNotContain("one.example", entry.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("known publisher", entry.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTPS", entry.TextContent, StringComparison.Ordinal);
        Assert.Equal("Reference 1: One", entry.QuerySelector("a.h")!.GetAttribute("aria-label"));
        Assert.Equal("#ref-1", entry.QuerySelector("a.h")!.GetAttribute("href"));
    }

    private void ManyCitations(int count)
    {
        Finished();
        var run = Runs.Runs[Id];
        var refs = Enumerable.Range(1, count).Select(n => new Reference(n, new SourceId(n), new Uri($"https://s{n}.example/"), $"Source {n}", $"Source {n}.")).ToList();
        var sources = refs.Select(r => new Source(r.Source, r.Url, r.Title, "fake", "q", 0) { Score = new SourceScore(50 + r.Number, CredibilityLevel.Medium, ["HTTPS"]), Included = true }).ToList();
        var cites = string.Concat(refs.Select(r => $"[{r.Number}]"));
        var markdown = $"# T\n\n## Diving\n\nThey dive {cites}.\n\n## References\n\n1. x\n";
        Runs.Runs[Id] = run with { References = refs, Sources = sources, ReportMarkdown = markdown, CitationOffsets = null };
    }

    [Fact]
    public void A_paragraph_citing_no_more_than_the_fold_shows_every_source_and_no_disclosure()
    {
        ManyCitations(4);
        var page = RenderRun();

        Assert.Equal(4, page.FindAll(".report .gnote .ni").Count);
        Assert.Empty(page.FindAll(".report .gnote .more-notes"));
    }

    [Fact]
    public void A_paragraph_citing_more_than_the_fold_shows_the_first_four_and_folds_the_rest_in_a_details()
    {
        ManyCitations(9);
        var page = RenderRun();

        var more = page.Find(".report .gnote details.more-notes");
        Assert.Equal("+5 more", more.QuerySelector("summary")!.TextContent.Trim());
        Assert.Equal(5, more.QuerySelectorAll(".ni").Length);
        Assert.Equal(4, page.FindAll(".report .gnote .nis > .ni").Count);
        Assert.Equal(9, page.FindAll(".report .gnote .ni").Count);
        Assert.Equal("5", more.QuerySelector(".ni")!.GetAttribute("data-ref"));
        Assert.False(more.HasAttribute("open"));
    }

    [Fact]
    public void Opening_the_disclosure_needs_no_script_it_is_a_details_element()
    {
        ManyCitations(6);
        var page = RenderRun();

        var more = page.Find(".report .gnote details.more-notes");
        more.SetAttribute("open", string.Empty);

        Assert.True(page.Find(".report .gnote details.more-notes").HasAttribute("open"));
        Assert.Equal("+2 more", page.Find(".report .gnote details.more-notes > summary").TextContent.Trim());
    }

    [Fact]
    public void A_cited_source_that_was_never_read_says_search_result_only_not_a_dash()
    {
        Finished();
        var run = Runs.Runs[Id];
        Runs.Runs[Id] = run with { Sources = [run.Sources[0] with { PageRead = false, Reader = null }] };
        var page = RenderRun();

        Assert.Equal("search result only", page.Find(".references tr.refrow .rdr").TextContent.Trim());
    }

    [Fact]
    public void A_cited_source_that_was_read_names_its_reader()
    {
        Finished();
        var page = RenderRun();

        Assert.Equal("builtin", page.Find(".references tr.refrow .rdr").TextContent.Trim());
    }

    [Fact]
    public void Chat_text_is_shown_as_text_never_as_markup()
    {
        Finished();
        Runs.Events[Id] = [new ChatEntry("plan#2", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply, "<script>alert(1)</script><b>bold</b>")];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("<script>alert(1)</script>", page.Find(".lane-plan pre").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll(".lane-plan pre b"));
    }

    [Fact]
    public void A_kind_chip_hides_that_kind_in_its_own_column_only()
    {
        Finished();
        Runs.Events[Id] =
        [
            new ChatEntry("plan#2", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Input, "Question: asked"),
            new ChatEntry("plan#3", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply, "answered"),
            new ChatEntry("search-0#2", ChatLane.Search, "search-0", "Search", ChatEntryKind.Input, "Question: also asked"),
        ];
        var page = RenderRun();
        page.WaitForAssertion(() => Assert.Contains("asked", page.Find(".lane-plan").TextContent, StringComparison.Ordinal));

        var chip = page.FindAll(".lane-plan .chip").Single(c => c.TextContent.Trim() == "input");
        Assert.Equal("true", chip.GetAttribute("aria-pressed"));
        chip.Click();

        Assert.DoesNotContain("Question: asked", page.Find(".lane-plan").TextContent, StringComparison.Ordinal);
        Assert.Contains("answered", page.Find(".lane-plan").TextContent, StringComparison.Ordinal);
        Assert.Contains("also asked", page.Find(".lane-search").TextContent, StringComparison.Ordinal);
        Assert.Equal("false", page.FindAll(".lane-plan .chip").Single(c => c.TextContent.Trim() == "input").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Gannets_own_notes_show_under_the_notes_chip_apart_from_model_replies()
    {
        Finished();
        Runs.Events[Id] = [new ChatEntry("read-S1#4", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Note, "No findings from this source.")];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("No findings", page.Find(".lane-read .entry.note").TextContent, StringComparison.Ordinal));
        Assert.Contains(page.FindAll(".lane-read .chip"), c => c.TextContent.Trim() == "notes");
    }

    private static SourceRef Ref(int n) => new(new SourceId(n), "T" + n, new Uri("https://t" + n + ".example/"));

    [Theory]
    [InlineData(RunStatus.Running, "not read yet")]
    [InlineData(RunStatus.Completed, "not read")]
    [InlineData(RunStatus.Failed, "not read")]
    [InlineData(RunStatus.Cancelled, "not read")]
    public void An_unread_source_says_not_read_yet_only_while_the_run_is_active(RunStatus status, string word)
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, status);
        Runs.Events[Id] = [new SearchStarted(0, "q", null), new SearchResults(0, "q", [Ref(1)])];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Equal(word, page.Find(".src .read-state").TextContent.Trim()));
    }

    [Theory]
    [InlineData("gone", "page gone")]
    [InlineData("challenge", "could not be read")]
    public void A_source_that_failed_to_read_says_page_gone_only_when_the_page_is_missing(string error, string word)
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Completed);
        Runs.Events[Id] =
        [
            new SearchStarted(0, "q", null),
            new SearchResults(0, "q", [Ref(1)]),
            new PageReadStarted(new SourceId(1), new Uri("https://t1.example/")),
            new PageReadFailed(new SourceId(1), "builtin", error, "m"),
        ];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Equal(word, page.Find(".src .read-state").TextContent.Trim()));
    }

    [Fact]
    public void Repeated_failed_searches_are_one_row_with_a_count_and_the_reason()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Failed);
        var events = new List<RunEvent>();
        foreach (var q in new[] { "a", "b", "c" })
        {
            events.Add(new SearchStarted(0, q, null));
            events.Add(new SearchFailed(0, q, "duckduckgo", "challenge", "blocked"));
        }

        events.Add(new SearchStarted(0, "d", null));
        events.Add(new SearchResults(0, "d", [Ref(1)]));
        Runs.Events[Id] = events;
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("3 searches failed", page.Find(".failed-group").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("@if", page.Find(".failed-group").TextContent, StringComparison.Ordinal);
        Assert.Contains("duckduckgo: challenge", page.Find(".failed-group .error").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".failed-group"));
        Assert.Equal(2, page.FindAll(".search-strip .srch").Count);
    }

    [Fact]
    public void A_run_with_no_conversations_says_so_instead_of_waiting()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Failed);
        Runs.Events[Id] = [];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll(".lane-empty").Count));
        Assert.Empty(page.FindAll(".chat-columns .chip"));
        Assert.DoesNotContain("waiting", page.Find(".chat-columns").TextContent, StringComparison.Ordinal);
        Assert.Contains("nothing recorded", page.Find(".lane-search .stt").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Until_the_saved_events_are_read_the_page_says_it_is_loading_and_shows_no_zeroes()
    {
        Finished();
        var gate = Runs.EventsGate = new TaskCompletionSource();
        var page = RenderRun();

        Assert.Contains("Loading the run", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("No searches were run", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("searches <b>0</b>", page.Markup, StringComparison.Ordinal);

        gate.SetResult();
        page.WaitForAssertion(() => Assert.DoesNotContain("Loading the run", page.Markup, StringComparison.Ordinal), Patient);
    }

    [Fact]
    public void A_live_run_is_seeded_from_the_events_saved_so_far_before_any_watch_pushes_one()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        Runs.Events[Id] = [new SearchStarted(0, "seeded query", null)];
        Runs.Feeds[Id] = new LiveFeed();
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("seeded query", page.Markup, StringComparison.Ordinal), Patient);
        Assert.DoesNotContain("Loading the run", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_live_run_shows_the_live_text_and_a_finished_one_only_the_saved_copy()
    {
        var feed = Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();

        await feed.PushAsync(new ChatEntryLive("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "full page text"));
        await feed.PushAsync(new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "(page text not kept)"));
        page.WaitForAssertion(() => Assert.Contains("full page text", page.Find(".lane-read").TextContent, StringComparison.Ordinal), Patient);
        Assert.DoesNotContain("not kept", page.Find(".lane-read").TextContent, StringComparison.Ordinal);

        // The same run, loaded again once it has finished: only the saved copy exists.
        Runs.Feeds.Remove(Id);
        Runs.Events[Id] = [new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "S1 One: page text (14 characters); page text not kept")];
        var again = RenderRun();
        again.WaitForAssertion(() => Assert.Contains("page text not kept", again.Find(".lane-read").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("full page text", again.Find(".lane-read").TextContent, StringComparison.Ordinal);
        feed.Complete();
    }

    [Fact]
    public async Task The_page_draws_at_most_every_100_milliseconds_and_never_leaves_the_last_event_unshown()
    {
        var feed = Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();

        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));
        var beforeOneDraw = page.RenderCount;
        await feed.PushAsync(new SectionDelta(0, "a"));
        Assert.Equal(beforeOneDraw, page.RenderCount);
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("a", page.Find(".lane-write pre").TextContent), Patient);
        var drawn = page.RenderCount;
        var oneDraw = drawn - beforeOneDraw;

        // Three more events inside the same 100 ms: nothing is drawn until the clock moves, then one draw shows all three.
        await feed.PushAsync(new SectionDelta(0, "b"));
        await feed.PushAsync(new SectionDelta(0, "c"));
        await feed.PushAsync(new SectionDelta(0, "d"));
        Assert.Equal(drawn, page.RenderCount);
        Assert.Equal("a", page.Find(".lane-write pre").TextContent);

        Time.Advance(TimeSpan.FromMilliseconds(100));

        page.WaitForAssertion(() => Assert.Equal("abcd", page.Find(".lane-write pre").TextContent), Patient);
        Assert.Equal(drawn + oneDraw, page.RenderCount);
        feed.Complete();
    }

    [Fact]
    public async Task Leaving_the_page_ends_the_subscription()
    {
        var feed = Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();
        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));
        Assert.Equal(1, Runs.OpenWatchers);

        await DisposeComponentsAsync();

        await Runs.AllWatchersReleased.WaitAsync(Patient);
        Assert.Equal(0, Runs.OpenWatchers);
    }

    [Fact]
    public async Task Moving_to_another_run_stops_the_first_runs_watch_before_the_second_is_loaded()
    {
        const string Other = "r_zyxwvutsrqpo";
        Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        Runs.Runs[Other] = FakeRunService.Record(Other, RunStatus.Running, question: "Where do puffins nest?");
        var page = RenderRun();
        await Runs.Feeds[Id].PushAsync(new SectionStarted(0, 1, "Intro"));
        Assert.Equal(1, Runs.OpenWatchers);

        // The second run's events are held, so the page is between the two runs.
        Runs.EventsGate = new TaskCompletionSource();
        page.Render(p => p.Add(x => x.Id, Other));

        page.WaitForAssertion(() => Assert.Contains("Where do puffins nest?", page.Find("h1").TextContent, StringComparison.Ordinal), Patient);
        await Runs.AllWatchersReleased.WaitAsync(Patient);
        Assert.Equal(0, Runs.OpenWatchers);
        Runs.EventsGate.SetResult();
    }

    private int replaySteps;

    /// <summary>Waits for the page to ask for its next 40 ms step, moves the fake clock on by it, and waits for the page to show the next event.</summary>
    private async Task NextReplayStepAsync(IRenderedComponent<RunPage> page)
    {
        replaySteps++;

        // The page sets a 40 ms timer after each event it shows; advancing before that timer exists would move the clock past nothing.
        await Time.WhenTimersCreated(replaySteps, TimeSpan.FromMilliseconds(40));
        // The page raises OnAfterRender when it has drawn the next event; the test awaits that signal, never a timeout.
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object? sender, EventArgs e) => rendered.TrySetResult();
        page.OnAfterRender += OnRendered;
        try
        {
            Time.Advance(TimeSpan.FromMilliseconds(40));
            await rendered.Task;
        }
        finally
        {
            page.OnAfterRender -= OnRendered;
        }
    }

    [Fact]
    public async Task Replay_plays_the_saved_events_back_forty_milliseconds_apart()
    {
        Finished();
        var page = RenderRun();
        page.WaitForAssertion(() => Assert.Contains("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal));

        page.Find("button.replay").Click();

        // The first event is shown at once; the rest follow one 40 ms step each: the plan's chat entry, the plan, the search,
        // its chat entry, then the results that name source One.
        page.WaitForAssertion(() => Assert.Contains("Question: How do gannets dive?", page.Find(".lane-plan").TextContent, StringComparison.Ordinal), Patient);
        Assert.NotEmpty(page.FindAll("button.replay[disabled]"));
        Assert.DoesNotContain("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal);
        for (var step = 1; step < 4; step++)
        {
            await NextReplayStepAsync(page);
            Assert.DoesNotContain("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal);
        }

        await NextReplayStepAsync(page);
        Assert.Contains("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal);

        while (page.FindAll("button.replay[disabled]").Count > 0)
        {
            await NextReplayStepAsync(page);
        }

        Assert.Contains("One", page.Find(".search-strip").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Resume_starts_watching_again()
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Interrupted) with { Error = "The server stopped." };
        var page = RenderRun();

        page.Find("button.resume").Click();

        Assert.Equal([Id], Runs.Resumed);
    }

    [Fact]
    public async Task A_watch_that_fails_says_so_in_gannets_words_and_never_shows_the_exception()
    {
        var feed = Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();
        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));

        feed.Fault(new InvalidOperationException("secret store path /var/gannet/x"));

        page.WaitForAssertion(() => Assert.Contains("Live updates stopped", page.Find(".watch-lost[role=alert]").TextContent, StringComparison.Ordinal), Patient);
        Assert.DoesNotContain("secret store", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Copy_markdown_puts_the_report_on_the_clipboard_and_says_so()
    {
        Finished();
        JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true).SetVoidResult();
        var page = RenderRun();

        page.Find("button.copy-md").Click();

        page.WaitForAssertion(() => Assert.Contains("Copied", page.Find(".copy-state").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(page.FindAll(".copy-state .ti-check"));
        JSInterop.VerifyInvoke("navigator.clipboard.writeText");
        Time.Advance(TimeSpan.FromSeconds(3));
        page.WaitForAssertion(() => Assert.DoesNotContain("Copied", page.Find(".copy-state").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_clipboard_that_refuses_is_said_so()
    {
        Finished();
        JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true).SetException(new JSException("denied"));
        var page = RenderRun();

        page.Find("button.copy-md").Click();

        page.WaitForAssertion(() => Assert.Contains("Copy failed", page.Find(".copy-state").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void Each_citation_carries_its_reference_number_for_the_highlight_that_ties_it_to_its_note_and_row()
    {
        Finished();
        var page = RenderRun();

        Assert.Equal("1", page.Find("a.cite").GetAttribute("data-ref"));
        Assert.Equal("1", page.Find(".gnote .ni").GetAttribute("data-ref"));
        Assert.Equal("1", page.Find(".references tr.refrow").GetAttribute("data-ref"));
        var rule = page.Find(".report style").TextContent;
        Assert.Contains(".cite[data-ref=\"1\"]:is(:hover, :focus-visible)", rule, StringComparison.Ordinal);
        Assert.Contains(".ni[data-ref=\"1\"]", rule, StringComparison.Ordinal);
        Assert.Contains(".refrow[data-ref=\"1\"]", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void Redacted_text_in_either_form_carries_the_page_text_not_kept_tag()
    {
        Finished();
        Runs.Events[Id] =
        [
            new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "(page text not kept)"),
            new ChatEntry("read-S2#2", ChatLane.Read, "read-S2", "S2 Two", ChatEntryKind.Input, "S2 Two: page text (5 characters); page text not kept"),
        ];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".lane-read .entry.redacted .tag").Count), Patient);
    }

    [Fact]
    public void The_stage_tabs_move_with_the_arrow_keys_and_only_the_current_one_is_in_the_tab_order()
    {
        Finished();
        var page = RenderRun();
        var tabs = () => page.FindAll("button.lane-tab");
        Assert.Equal(["-1", "0", "-1", "-1"], tabs().Select(t => t.GetAttribute("tabindex")));

        tabs()[1].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Equal("true", tabs()[2].GetAttribute("aria-selected"));
        tabs()[2].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "End" });
        Assert.Equal("true", tabs()[3].GetAttribute("aria-selected"));
        tabs()[3].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Equal("true", tabs()[0].GetAttribute("aria-selected"));
        tabs()[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Equal("true", tabs()[3].GetAttribute("aria-selected"));
    }

    private async Task<(IRenderedComponent<RunPage> Page, LiveFeed Feed)> ActiveRunAsync()
    {
        var feed = Runs.Feeds[Id] = new LiveFeed();
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Running);
        var page = RenderRun();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("#live-plan")), Patient);
        await Task.CompletedTask;
        return (page, feed);
    }

    /// <summary>
    /// bUnit parses the markup again after each render, so a DOM node cannot be held across renders. "The same element" is
    /// tested as: the region's id is in the page exactly once, still inside the one announcer, at every step.
    /// </summary>
    private static void AssertSameElement(IRenderedComponent<RunPage> page, string selector)
    {
        Assert.Single(page.FindAll(selector));
        Assert.Single(page.FindAll(".live-announcer " + selector));
        Assert.Single(page.FindAll(".live-announcer"));
    }

    private static string Announced(IRenderedComponent<RunPage> page, string lane) => page.Find($"#live-{lane}").TextContent;

    [Theory]
    [InlineData("plan", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply)]
    [InlineData("search", ChatLane.Search, "search-0", "Search", ChatEntryKind.ToolResult)]
    [InlineData("read", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input)]
    public async Task An_active_runs_announcer_region_exists_first_and_keeps_the_live_text_when_the_saved_copy_arrives(string slug, ChatLane lane, string chat, string title, ChatEntryKind kind)
    {
        var (page, feed) = await ActiveRunAsync();
        var region = page.Find($"#live-{slug}");
        Assert.Equal("polite", region.GetAttribute("aria-live"));
        Assert.Equal("false", region.GetAttribute("aria-atomic"));
        Assert.Equal(string.Empty, region.TextContent);

        await feed.PushAsync(new ChatEntryLive($"{chat}#2", lane, chat, title, kind, "the full live text"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("the full live text", Announced(page, slug)), Patient);
        AssertSameElement(page, $"#live-{slug}");

        await feed.PushAsync(new ChatEntry($"{chat}#2", lane, chat, title, kind, "the saved text; page text not kept"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Contains("the full live text", page.Find($".lane-{slug}").TextContent, StringComparison.Ordinal), Patient);
        AssertSameElement(page, $"#live-{slug}");
        Assert.Single(page.FindAll($"#live-{slug}"));
        Assert.Equal("the full live text", Announced(page, slug));
        feed.Complete();
    }

    [Fact]
    public async Task An_active_runs_write_region_exists_first_and_grows_with_the_section_deltas()
    {
        var (page, feed) = await ActiveRunAsync();
        var region = page.Find("#live-write");
        Assert.Equal(string.Empty, region.TextContent);

        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".lane-write .chat")), Patient);
        AssertSameElement(page, "#live-write");
        Assert.Equal(string.Empty, Announced(page, "write"));

        await feed.PushAsync(new SectionDelta(0, "Gannets dive"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("Gannets dive", Announced(page, "write")), Patient);
        AssertSameElement(page, "#live-write");

        await feed.PushAsync(new SectionDelta(0, " from thirty metres"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("Gannets dive from thirty metres", Announced(page, "write")), Patient);
        AssertSameElement(page, "#live-write");
        feed.Complete();
    }

    [Fact]
    public async Task Two_sections_streaming_at_once_keep_the_write_region_on_one_until_it_drops()
    {
        var (page, feed) = await ActiveRunAsync();
        await feed.PushAsync(new SectionStarted(0, 2, "Intro"));
        await feed.PushAsync(new SectionStarted(1, 2, "Body"));
        await feed.PushAsync(new SectionDelta(0, "zero text"));
        await feed.PushAsync(new SectionDelta(1, "one text"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("zero text", Announced(page, "write")), Patient);
        AssertSameElement(page, "#live-write");

        await feed.PushAsync(new SectionWritten(0, "Intro", 0));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("one text", Announced(page, "write")), Patient);
        AssertSameElement(page, "#live-write");

        await feed.PushAsync(new SectionDelta(1, " and more"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("one text and more", Announced(page, "write")), Patient);
        feed.Complete();
    }

    [Fact]
    public async Task No_aria_live_element_sits_in_the_article_the_lanes_or_a_lane()
    {
        var (page, feed) = await ActiveRunAsync();
        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));
        await feed.PushAsync(new SectionDelta(0, "Gannets dive"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Equal("Gannets dive", Announced(page, "write")), Patient);

        Assert.Equal(4, page.FindAll("[aria-live]").Count);
        Assert.Empty(page.FindAll(".lanes [aria-live], .lane [aria-live], article [aria-live], article[aria-live], article[aria-atomic]"));
        var announcer = page.Find(".live-announcer");
        Assert.Contains("sr", announcer.ClassList);
        Assert.Equal(4, announcer.QuerySelectorAll("[aria-live]").Length);
        Assert.Null(announcer.Closest(".lanes"));
        Assert.Null(announcer.Closest(".lane"));
        feed.Complete();
    }

    [Fact]
    public void A_finished_run_has_no_aria_live_element_and_shows_the_saved_text_in_normal_markup()
    {
        Finished();
        Runs.Events[Id] = [.. Runs.Events[Id], new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "S1 One: page text (14 characters); page text not kept")];
        var page = RenderRun();

        page.WaitForAssertion(() => Assert.Contains("page text", page.Find(".lane-read").TextContent, StringComparison.Ordinal), Patient);
        Assert.Empty(page.FindAll("[aria-live]"));
        Assert.Empty(page.FindAll("[aria-atomic]"));
        Assert.NotEmpty(page.FindAll(".lane-read .entry"));
    }

    [Fact]
    public async Task A_finished_run_loaded_again_after_it_was_live_has_no_aria_live_element()
    {
        var (page, feed) = await ActiveRunAsync();
        await feed.PushAsync(new ChatEntryLive("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "full page text"));
        feed.Complete();

        Runs.Feeds.Remove(Id);
        Runs.Runs[Id] = FakeRunService.Record(Id, RunStatus.Completed);
        Runs.Events[Id] = [new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "S1 One: page text (14 characters); page text not kept")];
        var again = RenderRun();

        again.WaitForAssertion(() => Assert.Contains("page text not kept", again.Find(".lane-read").TextContent, StringComparison.Ordinal), Patient);
        Assert.Empty(again.FindAll("[aria-live]"));
    }

    [Fact]
    public async Task A_dropped_section_reads_dropped_with_no_tick_no_count_and_none_of_its_streamed_text()
    {
        var (page, feed) = await ActiveRunAsync();
        await feed.PushAsync(new SectionStarted(0, 1, "Intro"));
        await feed.PushAsync(new SectionDelta(0, "half a draft"));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Contains("half a draft", page.Find(".lane-write").TextContent, StringComparison.Ordinal), Patient);

        await feed.PushAsync(new SectionWritten(0, "Intro", 0));
        Time.Advance(TimeSpan.FromMilliseconds(100));
        page.WaitForAssertion(() => Assert.Contains("dropped", page.Find(".lane-write .chat-t").TextContent, StringComparison.Ordinal), Patient);

        var write = page.Find(".lane-write");
        Assert.DoesNotContain("half a draft", write.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("chars", write.TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".lane-write .chat-t .ti-check"));
        Assert.Equal(string.Empty, Announced(page, "write"));
        feed.Complete();
    }
}
