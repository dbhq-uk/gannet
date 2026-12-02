using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Web.Components.Run;

namespace Gannet.Web.Tests.Ui;

public class TimelineModelTests
{
    [Fact]
    public void Builds_rounds_queries_sources_findings_and_sections_from_events()
    {
        var s1 = new SourceId(1);
        var model = new TimelineModel();
        RunEvent[] events =
        [
            new PlanReady(new ResearchPlan("T", ["O"], [new PlannedQuery("q1", "p")], ["Intro", "Detail"])),
            new SearchStarted(0, "q1", "because"),
            new SearchResults(0, "q1", [new SourceRef(s1, "One", new Uri("https://one.example/"))]),
            new PageReadStarted(s1, new Uri("https://one.example/")),
            new PageReadFailed(s1, "builtin", "challenge", "blocked"),
            new PageRead(s1, "jina", 4200),
            new SourceScored(s1, 85, CredibilityLevel.High, true, ["Trusted domain: bbc.co.uk"]),
            new FindingsExtracted(s1, ["A fact."]),
            new GapChecked(0, ["Gap"], [new PlannedQuery("q2", "p")], true),
            new SearchStarted(1, "q2", null),
            new SectionStarted(0, 2, "Intro"),
            new SectionDelta(0, "Hello "),
            new SectionDelta(0, "world [S1]."),
            new SectionWritten(0, "Intro", 18),
            new CitationRemoved("Intro", "[S9]", "No source S9 was given to the writer in this run."),
        ];
        foreach (var e in events)
        {
            model.Apply(e);
        }

        Assert.Equal(2, model.Rounds.Count);
        Assert.Equal("because", model.Rounds[0].Queries[0].Reason);
        var source = model.Sources[s1];
        Assert.Equal(("read", "jina", 4200, 85), (source.State, source.Reader, source.Characters, source.Score));
        Assert.Equal(["builtin: challenge"], source.ReaderFailures);
        Assert.Equal(["A fact."], source.Findings);
        Assert.True(model.Gaps[0].SearchingAgain);
        Assert.Equal("Hello world [S1].", model.Sections[0].Text);
        Assert.True(model.Sections[0].Done);
        Assert.Contains(model.Notices, n => n.Contains("[S9]", StringComparison.Ordinal));
    }

    [Fact]
    public void Findings_sent_again_after_a_resume_replace_the_earlier_ones()
    {
        var s1 = new SourceId(1);
        var model = new TimelineModel();
        model.Apply(new SearchResults(0, "q", [new SourceRef(s1, "One", new Uri("https://one.example/"))]));
        model.Apply(new FindingsExtracted(s1, ["A fact.", "Another."]));
        model.Apply(new FindingsExtracted(s1, ["A fact.", "Another."]));

        Assert.Equal(["A fact.", "Another."], model.Sources[s1].Findings);
    }

    [Fact]
    public void A_section_sent_again_after_a_resume_shows_once_and_done()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 1, "Intro"));
        model.Apply(new SectionWritten(0, "Intro", 40));
        model.Apply(new SectionStarted(0, 1, "Intro"));
        model.Apply(new SectionWritten(0, "Intro", 40));

        var section = Assert.Single(model.Sections);
        Assert.True(section.Value.Done);
        Assert.Equal(40, section.Value.Characters);
    }

    [Fact]
    public void A_live_entry_and_its_saved_copy_show_once_with_the_live_text()
    {
        var model = new TimelineModel();
        model.Apply(new ChatEntryLive("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "full page text"));
        model.Apply(new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "(page text not kept)"));

        var entry = Assert.Single(Assert.Single(model.Chats[ChatLane.Read]).Entries);
        Assert.Equal("full page text", entry.Text);
    }

    [Fact]
    public void A_replay_shows_the_saved_copy_and_the_write_stream_gives_way_to_the_checked_reply()
    {
        var model = new TimelineModel();
        model.Apply(new ChatEntry("read-S1#2", ChatLane.Read, "read-S1", "S1 One", ChatEntryKind.Input, "(page text not kept)"));
        model.Apply(new SectionStarted(0, 1, "Intro"));
        model.Apply(new SectionDelta(0, "Draft [S9]"));
        Assert.Equal("Draft [S9]", Assert.Single(model.Chats[ChatLane.Write]).Entries.Single().Text);

        model.Apply(new ChatEntry("write-0#3", ChatLane.Write, "write-0", "Intro", ChatEntryKind.Reply, "Draft"));

        Assert.Equal("(page text not kept)", model.Chats[ChatLane.Read][0].Entries[0].Text);
        Assert.Equal(["Draft"], model.Chats[ChatLane.Write][0].Entries.Select(e => e.Text));
    }

    [Fact]
    public void A_later_live_entry_with_the_same_id_replaces_the_earlier_text()
    {
        var model = new TimelineModel();
        model.Apply(new ChatEntryLive("search-0#4", ChatLane.Search, "search-0", "Search", ChatEntryKind.ToolResult, "one"));
        model.Apply(new ChatEntryLive("search-0#4", ChatLane.Search, "search-0", "Search", ChatEntryKind.ToolResult, "one two"));

        Assert.Equal("one two", Assert.Single(model.Chats[ChatLane.Search][0].Entries).Text);
    }

    [Fact]
    public void Counters_follow_the_events()
    {
        var s1 = new SourceId(1);
        var s2 = new SourceId(2);
        var model = new TimelineModel();
        var start = new DateTimeOffset(2026, 12, 1, 2, 40, 0, TimeSpan.Zero);
        RunEvent[] events =
        [
            new SearchStarted(0, "q1", null) { At = start },
            new SearchResults(0, "q1", [new SourceRef(s1, "One", new Uri("https://one.example/")), new SourceRef(s2, "Two", new Uri("https://two.example/"))]) { At = start },
            new PageRead(s1, "builtin", 10) { At = start },
            new ModelUsage("plan", "m", 10, 5) { At = start },
            new ModelUsage("write", "m", 30, 15, 2) { At = start.AddSeconds(108) },
            new SectionStarted(0, 2, "A") { At = start },
            new SectionWritten(0, "A", 100) { At = start },
        ];
        foreach (var e in events)
        {
            model.Apply(e);
        }

        Assert.Equal(1, model.SearchCount);
        Assert.Equal((1, 2), (model.PagesRead, model.Sources.Count));
        Assert.Equal((1, 2), (model.SectionsDone, model.SectionTotal));
        Assert.Equal((3, 40L, 20L), (model.Usage.Calls, model.Usage.InputTokens, model.Usage.OutputTokens));
        Assert.Equal(TimeSpan.FromSeconds(108), model.Elapsed);
    }

    [Fact]
    public void Removed_citations_are_kept_for_the_notice_above_the_report()
    {
        var model = new TimelineModel();
        model.Apply(new CitationRemoved("Intro", "[S9]", "No source S9."));

        Assert.Equal("[S9]", Assert.Single(model.RemovedCitations).Citation);
    }

    [Fact]
    public void A_dropped_section_loses_its_draft_and_its_stream_entry_and_is_marked_dropped()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 2, "Intro"));
        model.Apply(new SectionDelta(0, "half a draft"));
        Assert.Contains(model.Chats[ChatLane.Write].Single().Entries, e => e.Id == "write-0#stream");

        model.Apply(new SectionWritten(0, "Intro", 0));

        var section = model.Sections[0];
        Assert.Equal(string.Empty, section.Text);
        Assert.True(section.Dropped);
        Assert.DoesNotContain(model.Chats[ChatLane.Write].SelectMany(c => c.Entries), e => e.Id == "write-0#stream");
        Assert.Equal(string.Empty, model.LiveText[ChatLane.Write]);
    }

    [Fact]
    public void Another_sections_start_or_finish_does_not_clear_the_announced_sections_text()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 2, "Intro"));
        model.Apply(new SectionDelta(0, "first words"));
        model.Apply(new SectionStarted(1, 2, "Body"));
        Assert.Equal("first words", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionDelta(1, "second words"));
        Assert.Equal("first words", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionDelta(0, " more"));
        Assert.Equal("first words more", model.LiveText[ChatLane.Write]);
    }

    [Fact]
    public void A_dropped_announced_section_hands_the_region_to_the_other_streaming_section()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 2, "Intro"));
        model.Apply(new SectionStarted(1, 2, "Body"));
        model.Apply(new SectionDelta(0, "zero"));
        model.Apply(new SectionDelta(1, "one"));

        model.Apply(new SectionWritten(0, "Intro", 0));
        Assert.Equal("one", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionDelta(1, " goes on"));
        Assert.Equal("one goes on", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionWritten(1, "Body", 8));
        Assert.Equal(string.Empty, model.LiveText[ChatLane.Write]);
    }

    [Fact]
    public void A_finished_other_section_leaves_the_announced_text_alone()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 2, "Intro"));
        model.Apply(new SectionStarted(1, 2, "Body"));
        model.Apply(new SectionDelta(0, "zero"));
        model.Apply(new SectionDelta(1, "one"));

        model.Apply(new SectionWritten(1, "Body", 3));
        Assert.Equal("zero", model.LiveText[ChatLane.Write]);
    }

    [Fact]
    public void Three_interleaved_sections_hand_the_region_to_the_lowest_index_still_streaming()
    {
        var model = new TimelineModel();
        for (var i = 0; i < 3; i++)
        {
            model.Apply(new SectionStarted(i, 3, $"S{i}"));
        }

        model.Apply(new SectionDelta(1, "b"));
        model.Apply(new SectionDelta(2, "c"));
        model.Apply(new SectionDelta(0, "a"));
        Assert.Equal("b", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionWritten(1, "S1", 1));
        Assert.Equal("a", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionWritten(0, "S0", 0));
        Assert.Equal("c", model.LiveText[ChatLane.Write]);

        model.Apply(new SectionWritten(2, "S2", 1));
        Assert.Equal(string.Empty, model.LiveText[ChatLane.Write]);
    }

    [Fact]
    public void A_written_section_keeps_its_stream_entry_until_the_saved_reply_arrives()
    {
        var model = new TimelineModel();
        model.Apply(new SectionStarted(0, 1, "Intro"));
        model.Apply(new SectionDelta(0, "a draft"));
        model.Apply(new SectionWritten(0, "Intro", 7));

        Assert.False(model.Sections[0].Dropped);
        Assert.Equal("a draft", model.Sections[0].Text);
        Assert.Contains(model.Chats[ChatLane.Write].Single().Entries, e => e.Id == "write-0#stream");

        model.Apply(new ChatEntry("write-0#2", ChatLane.Write, "write-0", "Intro", ChatEntryKind.Reply, "the checked text"));

        Assert.DoesNotContain(model.Chats[ChatLane.Write].Single().Entries, e => e.Id == "write-0#stream");
    }

    [Fact]
    public void Live_text_is_kept_when_the_saved_copy_of_the_entry_arrives_and_a_saved_only_model_has_none()
    {
        var model = new TimelineModel();
        model.Apply(new ChatEntryLive("plan#1", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply, "live words"));
        model.Apply(new ChatEntry("plan#1", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply, "saved; page text not kept"));
        Assert.Equal("live words", model.LiveText[ChatLane.Plan]);

        var saved = new TimelineModel();
        saved.Apply(new ChatEntry("plan#1", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Reply, "saved; page text not kept"));
        Assert.All(saved.LiveText.Values, v => Assert.Equal(string.Empty, v));
    }
}
