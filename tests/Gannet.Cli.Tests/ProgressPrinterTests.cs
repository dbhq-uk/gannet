using Gannet.Cli;
using Gannet.Core.Domain;
using Gannet.Core.Events;

namespace Gannet.Cli.Tests;

public class ProgressPrinterTests
{
    private static string Print(params RunEvent[] events)
    {
        var writer = new StringWriter();
        var printer = new ProgressPrinter(writer);
        foreach (var e in events)
        {
            printer.Print(e);
        }

        return writer.ToString();
    }

    [Fact]
    public void Prints_one_plain_line_per_meaningful_event()
    {
        var text = Print(
            new SearchStarted(0, "gannet diving", "start"),
            new SearchResults(0, "gannet diving", [new SourceRef(new SourceId(1), "Diving", new Uri("https://a.example/"))]),
            new PageRead(new SourceId(1), "builtin", 5432),
            new PageReadFailed(new SourceId(2), "builtin", "challenge", "The site answered with a bot challenge page."),
            new GapChecked(0, ["Nesting"], [new PlannedQuery("gannet nesting sites", "p")], true),
            new SectionStarted(0, 2, "Diving"),
            new SectionDelta(0, "streamed text"),
            new ReportReady(0.92, 4));

        Assert.Contains("search: gannet diving", text, StringComparison.Ordinal);
        Assert.Contains("  found 1: S1", text, StringComparison.Ordinal);
        Assert.Contains("  read S1 via builtin (5,432 characters)", text, StringComparison.Ordinal);
        Assert.Contains("  builtin could not read S2 (challenge)", text, StringComparison.Ordinal);
        Assert.Contains("gap check: searching again (1 search)", text, StringComparison.Ordinal);
        Assert.Contains("writing 1/2: Diving", text, StringComparison.Ordinal);
        Assert.DoesNotContain("streamed text", text, StringComparison.Ordinal);
        Assert.Contains("report ready: 4 references, citation coverage 92%", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Prints_gannets_own_notes_but_never_model_or_page_text()
    {
        var text = Print(
            new ChatEntry("e1", ChatLane.Write, "write", "Writer", ChatEntryKind.Note, "Dropped the section 'Colonies': it had no sources."),
            new ChatEntry("e2", ChatLane.Write, "write", "Writer", ChatEntryKind.Reply, "MODEL-REPLY-TEXT"),
            new ChatEntryLive("e3", ChatLane.Read, "read", "Reader", ChatEntryKind.ToolResult, "PAGE-TEXT"),
            new ChatEntryLive("e4", ChatLane.Read, "read", "Reader", ChatEntryKind.Note, "Dropped the section 'Colonies': it had no sources."));

        Assert.Equal("gannet: Dropped the section 'Colonies': it had no sources." + Environment.NewLine, text);
    }

    [Fact]
    public void Prints_the_resume_note_that_arrives_as_a_chat_note()
    {
        var text = Print(new ChatEntry("e1", ChatLane.Plan, "plan", "Planner", ChatEntryKind.Note, "The saved progress could not be restored, so the run started again."));

        Assert.Equal("gannet: The saved progress could not be restored, so the run started again." + Environment.NewLine, text);
    }

    [Fact]
    public void Prints_search_failures_scores_citations_and_the_finish()
    {
        var text = Print(
            new SearchFailed(0, "q", "tavily", "rate-limited", "Tavily is rate limiting this key."),
            new SourceScored(new SourceId(3), 12, CredibilityLevel.Low, false, []),
            new SourceScored(new SourceId(4), 80, CredibilityLevel.High, true, []),
            new CitationRemoved("Diving", "S99", "no such source"),
            new RunFinished(RunStatus.Cancelled, null),
            new RunFinished(RunStatus.Failed, "No usable sources."));

        Assert.Contains("  search failed (rate-limited): Tavily is rate limiting this key.", text, StringComparison.Ordinal);
        Assert.Contains("  S3 left out: credibility 12", text, StringComparison.Ordinal);
        Assert.DoesNotContain("S4", text, StringComparison.Ordinal);
        Assert.Contains("  removed S99 in Diving: no such source", text, StringComparison.Ordinal);
        Assert.Contains("finished: cancelled", text, StringComparison.Ordinal);
        Assert.Contains("finished: failed - No usable sources.", text, StringComparison.Ordinal);
    }
}
