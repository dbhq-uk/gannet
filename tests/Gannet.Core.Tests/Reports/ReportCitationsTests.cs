using Gannet.Core.Citations;
using Gannet.Core.Domain;
using Gannet.Core.Reports;

namespace Gannet.Core.Tests.Reports;

public class ReportCitationsTests
{
    private static readonly Source[] Sources = [new(new SourceId(1), new Uri("https://example.com/1"), "One", "test", "q", 0)];

    private static Report Assemble() => ReportAssembler.Assemble(
        "Why [1]?",
        new ResearchPlan("Topic", ["Find out [1]"], [new PlannedQuery("q", "p")], ["Notes [1]"]),
        [new ReportSection("Notes [1]", "\n  Typed [1] in prose, `[1]` in code. Real [S1].\n\n```\n[1] fenced\n```\n")],
        Sources,
        CitationStyles.Get("apa"),
        new DateOnly(2026, 12, 1));

    [Fact]
    public void Only_the_numberers_citation_is_recorded_not_a_number_the_model_typed_anywhere()
    {
        var report = Assemble();

        var at = Assert.Single(report.CitationOffsets!);
        Assert.Equal("[1]", report.Markdown.Substring(at, 3));
        Assert.Equal(report.Markdown.IndexOf("Real [1]", StringComparison.Ordinal) + 5, at);
        Assert.Contains("# Why [1]?", report.Markdown, StringComparison.Ordinal);
        Assert.Contains("1. Find out [1]", report.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Notes", report.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_sections_citations_are_recorded_at_their_exact_place_in_the_whole_report()
    {
        var report = ReportAssembler.Assemble(
            "Why?",
            new ResearchPlan("Topic", ["Find out"], [new PlannedQuery("q", "p")], ["First", "Second"]),
            [new ReportSection("First", "\n  One cites [S1] here.\n"), new ReportSection("Second", "\n\n  Two cites [S1] and again [S1].\n")],
            Sources,
            CitationStyles.Get("apa"),
            new DateOnly(2026, 12, 1));

        var second = report.Markdown.IndexOf("## Second", StringComparison.Ordinal);
        var expected = new[]
        {
            report.Markdown.IndexOf("One cites [1]", StringComparison.Ordinal) + "One cites ".Length,
            report.Markdown.IndexOf("Two cites [1]", second, StringComparison.Ordinal) + "Two cites ".Length,
            report.Markdown.IndexOf("again [1]", second, StringComparison.Ordinal) + "again ".Length,
        };
        Assert.Equal(expected, report.CitationOffsets);
        Assert.All(report.CitationOffsets!, at => Assert.Equal("[1]", report.Markdown.Substring(at, 3)));
    }

    [Fact]
    public void The_markdown_carries_no_marker_so_exports_stay_plain()
    {
        var report = Assemble();

        Assert.DoesNotContain("⁠", report.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("cite-", report.Markdown, StringComparison.Ordinal);
        var text = ReportExporters.Get("txt").Export(report.Markdown, "t");
        Assert.Contains("Real [1].", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Marking_links_only_the_recorded_citation()
    {
        var report = Assemble();
        var token = ReportCitations.NewToken();

        var html = ReportExporters.RenderHtmlFragment(ReportCitations.Mark(report.Markdown, report.CitationOffsets, token), token);

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "href=\"#cite-"));
        Assert.Contains($"<a href=\"#cite-{token}-1\">[1]</a>", html, StringComparison.Ordinal);
        Assert.Contains("Typed [1] in prose", html, StringComparison.Ordinal);
        Assert.Contains("Why [1]?", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_the_model_wrote_to_a_cite_address_is_not_a_citation()
    {
        var token = ReportCitations.NewToken();
        var markdown = "Forged [1](#cite-guess-1) and real [1].";

        var html = ReportExporters.RenderHtmlFragment(ReportCitations.Mark(markdown, [markdown.LastIndexOf("[1]", StringComparison.Ordinal)], token), token);

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, "href=\"#cite-"));
        Assert.DoesNotContain("cite-guess", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_saved_before_positions_were_recorded_reads_every_number_outside_code_as_a_citation()
    {
        var markdown = "Old [1] and `[2]` and [3].\n\n```\n[4]\n```\n";

        var offsets = ReportCitations.LegacyOffsets(markdown);

        Assert.Equal([markdown.IndexOf("[1]", StringComparison.Ordinal), markdown.IndexOf("[3]", StringComparison.Ordinal)], offsets);
    }

    [Fact]
    public void A_position_that_does_not_start_a_number_is_ignored()
    {
        var token = ReportCitations.NewToken();

        Assert.Equal("Plain text [1].", ReportCitations.Mark("Plain text [1].", [0, 99, -1], token));
    }
}
