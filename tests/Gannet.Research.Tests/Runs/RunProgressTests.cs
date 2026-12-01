using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Research.Runs;

namespace Gannet.Research.Tests.Runs;

public class RunProgressTests
{
    [Fact]
    public void Progress_counts_what_the_events_show()
    {
        var plan = new ResearchPlan("T", ["o"], [new PlannedQuery("q", "p")], ["A", "B"]);
        var events = new RunEvent[]
        {
            new PlanReady(plan),
            new SearchStarted(0, "q", null),
            new SourceScored(new SourceId(1), 80, CredibilityLevel.High, true, []),
            new FindingsExtracted(new SourceId(1), ["a", "b"]),
            new SectionStarted(0, 2, "A"),
            new SectionWritten(0, "A", 100),
        };

        var progress = RunProgress.From(events);

        Assert.Equal("write", progress.Step);
        Assert.Equal(2, progress.Findings);
        Assert.Equal(1, progress.SectionsWritten);
        Assert.Equal(2, progress.SectionsTotal);
        Assert.Equal(6, progress.Events);
        Assert.Equal(new RunProgress(null, 0, 0, 0, 0, 0, 0), RunProgress.From([]));
    }

    [Fact]
    public void A_resumed_run_that_repeats_events_is_counted_once()
    {
        var plan = new ResearchPlan("T", ["o"], [new PlannedQuery("q", "p")], ["A", "B"]);
        var s1 = new SourceRef(new SourceId(1), "One", new Uri("https://one.example/"));
        var s2 = new SourceRef(new SourceId(2), "Two", new Uri("https://two.example/"));
        var events = new RunEvent[]
        {
            new PlanReady(plan),
            new SearchResults(0, "q", [s1, s2]),
            new PageRead(new SourceId(1), "r", 10),
            new PageRead(new SourceId(2), "r", 10),
            new FindingsExtracted(new SourceId(1), ["a", "b"]),
            new FindingsExtracted(new SourceId(2), ["c"]),
            new SectionStarted(0, 2, "A"),
            new SectionWritten(0, "A", 100),
            new SectionStarted(1, 2, "B"),
            new SectionWritten(1, "B", 100),
            new RunStarted(ResearchMode.Agent, "m", "f", "s", [], true),
            new SearchResults(0, "q", [s1, s2]),
            new PageRead(new SourceId(1), "r", 10),
            new FindingsExtracted(new SourceId(1), ["a", "b"]),
            new SectionStarted(1, 2, "B"),
            new SectionWritten(1, "B", 100),
        };

        var progress = RunProgress.From(events);

        Assert.Equal(2, progress.Sources);
        Assert.Equal(2, progress.PagesRead);
        Assert.Equal(3, progress.Findings);
        Assert.Equal(2, progress.SectionsWritten);
        Assert.Equal(16, progress.Events);
    }

    [Fact]
    public void Findings_and_sections_sent_again_after_a_resume_are_counted_once()
    {
        var s1 = new SourceId(1);
        RunEvent[] events =
        [
            new FindingsExtracted(s1, ["a", "b"]),
            new SectionStarted(0, 2, "One"),
            new SectionWritten(0, "One", 50),
            new FindingsExtracted(s1, ["a", "b"]),
            new SectionStarted(0, 2, "One"),
            new SectionWritten(0, "One", 50),
        ];

        var progress = RunProgress.From(events);

        Assert.Equal(2, progress.Findings);
        Assert.Equal(1, progress.SectionsWritten);
    }
}
