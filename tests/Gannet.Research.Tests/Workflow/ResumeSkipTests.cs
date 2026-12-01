using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Storage;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

/// <summary>A run stopped inside the extract or write step resumes without redoing what that step had finished.</summary>
public class ResumeSkipTests
{
    private static ResearchState WriteInput(Harness h) => h.Initial with
    {
        Plan = new ResearchPlan("Gannets", ["How gannets dive"], [new PlannedQuery("q", "p")], ["Diving", "Colonies"]),
        Sources =
        [
            new(new SourceId(1), new Uri("https://a.example/dive"), "Diving", "fake", "q", 0) { Included = true, Extracted = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
            new(new SourceId(2), new Uri("https://c.example/colony"), "Colonies", "fake", "q", 0) { Included = true, Extracted = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
        ],
        Findings = [new(new SourceId(1), "Gannets dive from 30 m."), new(new SourceId(2), "Gannets nest in colonies.")],
    };

    private static ResearchState ExtractInput(Harness h) => h.Initial with
    {
        Sources =
        [
            Page(1, "https://a.example/dive", "Diving"),
            Page(2, "https://c.example/colony", "Colonies"),
        ],
    };

    private static Source Page(int n, string url, string title) =>
        new(new SourceId(n), new Uri(url), title, "fake", "q", 0)
        {
            Included = true,
            PageRead = true,
            Reader = "builtin",
            Score = new SourceScore(55, CredibilityLevel.Medium, []),
        };

    private static bool Mentions(IReadOnlyList<ChatMessage> messages, string text) =>
        ScriptedChatClient.UserText(messages).Contains(text, StringComparison.Ordinal);

    [Fact]
    public async Task A_resumed_write_step_keeps_the_sections_it_finished()
    {
        var blobs = new InMemoryBlobStore();

        // First process: the second section is cut short by the stop, after the first has been written.
        using var first = new Harness(progressStore: blobs);
        first.Overrides["writer"] = m => Mentions(m, "Section: Colonies\n") ? throw new OperationCanceledException() : ScriptedChatClient.Text(ScriptedResearch.SectionText);
        await Assert.ThrowsAnyAsync<Exception>(() => first.RunStepAsync(new WriteExecutor(first.Context), WriteInput(first)));
        Assert.Contains(first.AllEvents, e => e is SectionWritten { Index: 0 });

        // Second process: a fresh context over the same storage.
        using var second = new Harness(progressStore: blobs);
        var (output, events) = await second.RunStepAsync(new WriteExecutor(second.Context), WriteInput(second));

        var calls = second.Model.Calls.Where(c => ScriptedChatClient.RoleOf(c, null) == "writer").ToList();
        Assert.Single(calls);
        Assert.True(Mentions(calls[0], "Section: Colonies\n"));
        Assert.DoesNotContain(events, e => e is SectionWritten { Index: 0 } or SectionStarted { Index: 0 });
        Assert.Single(events.OfType<SectionWritten>());
        Assert.Equal(["Diving", "Colonies"], output.Sections.Select(s => s.Title));
        Assert.All(output.Sections, s => Assert.DoesNotContain("[S99]", s.Markdown, StringComparison.Ordinal));
        Assert.Equal(2, output.Sections.Count);
    }

    [Fact]
    public async Task A_saved_section_for_other_findings_is_written_again()
    {
        var blobs = new InMemoryBlobStore();
        using var first = new Harness(progressStore: blobs);
        await first.RunStepAsync(new WriteExecutor(first.Context), WriteInput(first));

        using var second = new Harness(progressStore: blobs);
        var changed = WriteInput(second) with { Findings = [new(new SourceId(1), "Different finding.")] };
        await second.RunStepAsync(new WriteExecutor(second.Context), changed);

        Assert.Equal(2, second.Model.Calls.Count(c => ScriptedChatClient.RoleOf(c, null) == "writer"));
    }

    [Fact]
    public async Task A_resumed_extract_step_keeps_the_findings_it_finished()
    {
        var blobs = new InMemoryBlobStore();

        using var first = new Harness(progressStore: blobs);
        first.Overrides["extractor"] = m => Mentions(m, "Colonies") ? throw new OperationCanceledException() : ScriptedChatClient.Text("""{"findings":["Gannets dive."]}""");
        await Assert.ThrowsAnyAsync<Exception>(() => first.RunStepAsync(new ExtractExecutor(first.Context), ExtractInput(first)));

        using var second = new Harness(progressStore: blobs);
        second.Overrides["extractor"] = _ => ScriptedChatClient.Text("""{"findings":["Gannets nest."]}""");
        var (output, events) = await second.RunStepAsync(new ExtractExecutor(second.Context), ExtractInput(second));

        Assert.Single(second.Model.Calls);
        Assert.Equal(1, second.Reader.Calls);
        Assert.Equal([new SourceId(2)], events.OfType<FindingsExtracted>().Select(e => e.Source));
        Assert.Equal(["Gannets dive.", "Gannets nest."], output.Findings.Select(f => f.Text));
        Assert.All(output.Sources, s => Assert.True(s.Extracted));
        Assert.Single(events.OfType<ModelUsage>());
    }

    [Fact]
    public async Task Progress_sits_under_the_checkpoint_folder_and_holds_no_page_text()
    {
        var blobs = new InMemoryBlobStore();
        using var h = new Harness(progressStore: blobs);
        await h.RunStepAsync(new ExtractExecutor(h.Context), ExtractInput(h));
        await h.RunStepAsync(new WriteExecutor(h.Context), WriteInput(h));

        var keys = await blobs.ListAsync("checkpoints/r_testtesttest/", CancellationToken.None);
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            var text = System.Text.Encoding.UTF8.GetString((await blobs.GetAsync(key, CancellationToken.None))!);
            Assert.DoesNotContain(ScriptedResearch.PageSentinel, text, StringComparison.Ordinal);
        }
    }
}
