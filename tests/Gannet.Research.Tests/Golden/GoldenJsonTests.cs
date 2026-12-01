using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Storage;
using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Golden;

/// <summary>
/// Saved JSON written by an earlier build must still read (AGENTS.md rules 3 and 5). The files beside this class were
/// written once by the code of the day, with dummy text, and are read here, never regenerated. If a test here fails,
/// the change broke old saved runs or checkpoints: fix the change, not the file.
/// </summary>
public class GoldenJsonTests
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name));

    [Fact]
    public void An_old_run_record_reads()
    {
        var run = JsonSerializer.Deserialize<RunRecord>(Read("run.json"), GannetJson.Options)!;

        Assert.Equal("r_abcdefghijkm", run.Id);
        Assert.Equal("dan", run.Owner);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(ResearchMode.Fixed, run.Mode);
        Assert.Equal("An example question?", run.Request.Question);
        Assert.Equal("main", run.Request.MainModel);
        Assert.Equal(1, run.Request.Budget.MaxRounds);
        Assert.Equal("example query", run.Plan!.Queries[0].Query);
        Assert.Equal(new SourceId(1), run.Sources[0].Id);
        Assert.Equal(CredibilityLevel.High, run.Sources[0].Score!.Level);
        Assert.Contains("## References", run.ReportMarkdown, StringComparison.Ordinal);
        Assert.Equal(1.0, run.CitationCoverage);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), run.CreatedAt);
    }

    [Fact]
    public void Old_event_lines_read_as_the_right_event_types()
    {
        var events = Read("events.jsonl").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<RunEvent>(line, GannetJson.Options)!)
            .ToList();

        Assert.Equal(5, events.Count);
        var started = Assert.IsType<RunStarted>(events[0]);
        Assert.Equal(ResearchMode.Fixed, started.Mode);
        Assert.Equal("fake", started.Search);
        Assert.Equal("example query", Assert.IsType<PlanReady>(events[1]).Plan.Queries[0].Query);
        var note = Assert.IsType<ChatEntry>(events[2]);
        Assert.Equal(ChatEntryKind.Note, note.Kind);
        Assert.Equal(ChatLane.Plan, note.Lane);
        Assert.Equal(1, Assert.IsType<ModelUsage>(events[3]).Calls);
        var finished = Assert.IsType<RunFinished>(events[4]);
        Assert.Equal(RunStatus.Completed, finished.Status);
        Assert.Null(finished.Error);
    }

    [Fact]
    public void An_old_checkpoint_state_reads()
    {
        var state = JsonSerializer.Deserialize<ResearchState>(Read("state.json"), GannetJson.CreateOptions())!;

        Assert.Equal("r_abcdefghijkm", state.RunId);
        Assert.Equal(ResearchMode.Fixed, state.Mode);
        Assert.Equal("A dummy finding.", state.Findings[0].Text);
        Assert.Equal("next query", state.PendingQueries[0].Query);
        Assert.Equal("First section", state.Sections[0].Title);
        Assert.Equal(1, state.Round);
        Assert.Equal(1, state.PagesRead);
        Assert.True(state.Sources[0].Included);
    }
}
