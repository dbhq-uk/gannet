using Bunit;
using Gannet.Core.Citations;
using Gannet.Core.Domain;
using Gannet.Core.Reports;
using Gannet.Core.Storage;
using Gannet.Web.Components.Pages;

namespace Gannet.Web.Tests.Ui;

/// <summary>From assembling a report to the page and each export: only what the numberer wrote is a citation.</summary>
public class ReportCitationsPageTests : UiTestContext
{
    private const string Id = "r_abcdefghijkm";
    private static readonly Uri Url = new("https://one.example/");
    private static readonly Source One = new(new SourceId(1), Url, "One", "fake", "q", 0) { Score = new SourceScore(78, CredibilityLevel.High, ["HTTPS"]), Included = true };

    private static Report Assemble() => ReportAssembler.Assemble(
        "Why [1]?",
        new ResearchPlan("Topic", ["Find out [1]"], [new PlannedQuery("q", "p")], ["Notes [1]"]),
        [new ReportSection("Notes [1]", "Typed [1] in prose, `[1]` in code. Real [S1].\n\n```\n[1] fenced\n```")],
        [One],
        CitationStyles.Get("apa"),
        new DateOnly(2026, 12, 1));

    private RunRecord Record(Report report, bool recorded) => FakeRunService.Record(Id, RunStatus.Completed, report: report.Markdown) with
    {
        References = report.References,
        Sources = [One],
        CitationCoverage = report.CitationCoverage,
        CitationOffsets = recorded ? report.CitationOffsets : null,
        FinishedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void A_number_the_model_typed_stays_plain_text_on_the_page_and_the_real_citation_is_linked()
    {
        var report = Assemble();
        Runs.Runs[Id] = Record(report, recorded: true);

        var page = Render<RunPage>(p => p.Add(x => x.Id, Id));

        var cite = Assert.Single(page.FindAll(".report a.cite"));
        Assert.Equal("#ref-1", cite.GetAttribute("href"));
        Assert.Single(page.FindAll(".report .gnote .ni"));
        var text = page.Find(".report").TextContent;
        Assert.Contains("Typed [1] in prose", text, StringComparison.Ordinal);
        Assert.Contains("Why [1]?", text, StringComparison.Ordinal);
        Assert.Contains("Find out [1]", text, StringComparison.Ordinal);
        Assert.Contains("[1] fenced", page.Find(".report pre").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".report code a"));
        Assert.Empty(page.FindAll(".report h1 a, .report h2 a, .report ol a"));
    }

    [Fact]
    public void Every_export_and_the_clipboard_text_hold_plain_citations_and_no_stray_characters()
    {
        var report = Assemble();
        var run = Record(report, recorded: true);

        foreach (var format in new[] { "md", "html", "txt" })
        {
            var export = ReportExporters.Get(format).Export(run.ReportMarkdown!, run.Question);
            Assert.DoesNotContain("⁠", export, StringComparison.Ordinal);
            Assert.DoesNotContain("cite-", export, StringComparison.Ordinal);
            Assert.Contains("Real [1].", export, StringComparison.Ordinal);
        }

        Assert.Equal(report.Markdown, run.ReportMarkdown);
    }

    [Fact]
    public void A_report_saved_before_positions_were_recorded_still_links_its_numbers()
    {
        var report = Assemble();
        Runs.Runs[Id] = Record(report, recorded: false);

        var page = Render<RunPage>(p => p.Add(x => x.Id, Id));

        // The old reading: every [n] outside code (question heading, objective, typed and real in prose), as it was then. Code is left alone.
        Assert.Equal(4, page.FindAll(".report a.cite").Count);
        Assert.Empty(page.FindAll(".report code a, .report pre a"));
    }
}
