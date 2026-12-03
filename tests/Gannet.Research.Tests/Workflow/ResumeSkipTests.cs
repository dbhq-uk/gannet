using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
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
            new(new SourceId(1), new Uri("https://a.example/dive"), "Diving", "fake", "q", 0) { Included = true, Extracted = true, PageRead = true, ExtractedFromPage = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
            new(new SourceId(2), new Uri("https://c.example/colony"), "Colonies", "fake", "q", 0) { Included = true, Extracted = true, PageRead = true, ExtractedFromPage = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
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
        // The finished section is announced again with its saved length, with no model call and no usage for it.
        Assert.Single(events, e => e is SectionStarted { Index: 0 });
        Assert.Single(events, e => e is SectionWritten { Index: 0 });
        Assert.Equal(2, events.OfType<SectionWritten>().Count());
        Assert.Single(events.OfType<ModelUsage>());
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
        // The reused source is announced again (the saved log can lag behind), and only the second source costs a model call.
        Assert.Equal([new SourceId(1), new SourceId(2)], events.OfType<FindingsExtracted>().Select(e => e.Source.Number).Order().Select(n => new SourceId(n)));
        Assert.Equal(["Gannets dive."], events.OfType<FindingsExtracted>().Single(e => e.Source == new SourceId(1)).Findings);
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

    private sealed class FailingBlobStore(bool failReads, bool failWrites) : IBlobStore
    {
        public Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct) =>
            failWrites ? throw new IOException("disk full") : Task.CompletedTask;

        public Task<byte[]?> GetAsync(string key, CancellationToken ct) =>
            failReads ? throw new IOException("disk gone") : Task.FromResult<byte[]?>(null);

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_failed_extraction_is_not_saved_so_a_resume_tries_the_source_again()
    {
        var blobs = new InMemoryBlobStore();
        using var first = new Harness(progressStore: blobs);
        first.Overrides["extractor"] = _ => throw new RateLimitedException("fake", null, "slow down");
        var (failed, _) = await first.RunStepAsync(new ExtractExecutor(first.Context), ExtractInput(first));
        Assert.Empty(failed.Findings);
        Assert.Empty(await blobs.ListAsync("checkpoints/r_testtesttest/progress/", CancellationToken.None));

        using var second = new Harness(progressStore: blobs);
        second.Overrides["extractor"] = _ => ScriptedChatClient.Text("""{"findings":["Gannets dive."]}""");
        var (output, _) = await second.RunStepAsync(new ExtractExecutor(second.Context), ExtractInput(second));

        Assert.Equal(2, second.Model.Calls.Count);
        Assert.Equal(2, output.Findings.Count);
    }

    [Fact]
    public async Task A_saved_finding_for_another_url_is_extracted_again()
    {
        var blobs = new InMemoryBlobStore();
        using var first = new Harness(progressStore: blobs);
        await first.RunStepAsync(new ExtractExecutor(first.Context), ExtractInput(first));

        using var second = new Harness(progressStore: blobs);
        var moved = ExtractInput(second) with { Sources = [Page(1, "https://other.example/dive", "Diving")] };
        await second.RunStepAsync(new ExtractExecutor(second.Context), moved);

        Assert.Single(second.Model.Calls);
    }

    [Fact]
    public async Task A_corrupt_progress_blob_is_ignored()
    {
        var blobs = new InMemoryBlobStore();
        using var first = new Harness(progressStore: blobs);
        await first.RunStepAsync(new ExtractExecutor(first.Context), ExtractInput(first));
        await first.RunStepAsync(new WriteExecutor(first.Context), WriteInput(first));
        foreach (var key in await blobs.ListAsync("checkpoints/r_testtesttest/progress/", CancellationToken.None))
        {
            await blobs.PutAsync(key, "not json"u8.ToArray(), CancellationToken.None);
        }

        using var second = new Harness(progressStore: blobs);
        var (extracted, _) = await second.RunStepAsync(new ExtractExecutor(second.Context), ExtractInput(second));
        var (written, _) = await second.RunStepAsync(new WriteExecutor(second.Context), WriteInput(second));

        Assert.Equal(2, extracted.Findings.Count);
        Assert.Equal(2, written.Sections.Count);
        Assert.Equal(2, second.Model.Calls.Count(c => ScriptedChatClient.RoleOf(c, null) == "extractor"));
        Assert.Equal(2, second.Model.Calls.Count(c => ScriptedChatClient.RoleOf(c, null) == "writer"));
    }

    [Fact]
    public async Task A_dropped_section_is_written_again_on_resume()
    {
        var blobs = new InMemoryBlobStore();
        using var first = new Harness(progressStore: blobs);
        first.Overrides["writer"] = m => Mentions(m, "Section: Colonies\n") ? throw new RateLimitedException("fake", null, "slow down") : ScriptedChatClient.Text(ScriptedResearch.SectionText);
        var (partial, _) = await first.RunStepAsync(new WriteExecutor(first.Context), WriteInput(first));
        Assert.Single(partial.Sections);

        using var second = new Harness(progressStore: blobs);
        var (output, _) = await second.RunStepAsync(new WriteExecutor(second.Context), WriteInput(second));

        Assert.Equal(2, output.Sections.Count);
        var calls = second.Model.Calls.Where(c => ScriptedChatClient.RoleOf(c, null) == "writer").ToList();
        Assert.Single(calls);
        Assert.True(Mentions(calls[0], "Section: Colonies\n"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_progress_store_that_fails_does_not_fail_the_steps(bool failReads, bool failWrites)
    {
        using var h = new Harness(progressStore: new FailingBlobStore(failReads, failWrites));

        var (extracted, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), ExtractInput(h));
        var (written, _) = await h.RunStepAsync(new WriteExecutor(h.Context), WriteInput(h));

        Assert.Equal(2, extracted.Findings.Count);
        Assert.Equal(2, written.Sections.Count);
    }
}
