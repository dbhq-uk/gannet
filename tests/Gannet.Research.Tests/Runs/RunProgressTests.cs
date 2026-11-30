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
}
