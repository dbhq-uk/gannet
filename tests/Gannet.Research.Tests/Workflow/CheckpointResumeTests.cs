using System.Text;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Storage;
using Gannet.Research.Workflow;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Tests.Workflow;

public sealed class CheckpointResumeTests : IDisposable
{
    private readonly string diskRoot = Path.Combine(Path.GetTempPath(), "gannet-ckpt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(diskRoot))
        {
            Directory.Delete(diskRoot, recursive: true);
        }
    }

    public static TheoryData<string> Stores => ["memory", "disk"];

    private IBlobStore NewStore(string kind) => kind == "disk" ? new LocalDiskBlobStore(diskRoot) : new InMemoryBlobStore();

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Index_is_oldest_first_and_filters_by_parent(string kind)
    {
        var store = new BlobCheckpointStore(NewStore(kind));
        var value = JsonDocument.Parse("""{"x":1}""").RootElement;
        var first = await store.CreateCheckpointAsync("r_abcdefghijkm", value);
        var second = await store.CreateCheckpointAsync("r_abcdefghijkm", value, first);

        Assert.Equal([first, second], await store.RetrieveIndexAsync("r_abcdefghijkm"));
        Assert.Equal([second], await store.RetrieveIndexAsync("r_abcdefghijkm", first));
        Assert.Equal(1, (await store.RetrieveCheckpointAsync("r_abcdefghijkm", second)).GetProperty("x").GetInt32());
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Resume_after_stop_completes_and_rereads_pages(string kind)
    {
        var blobs = NewStore(kind);
        var manager = BlobCheckpointStore.CreateManager(blobs);

        // First process: run until extraction starts, then stop.
        using var first = new Harness(ResearchMode.Fixed, rounds: 0) { ExtractGate = new TaskCompletionSource() };
        var afterScore = await RunUntilScoredThenCancelAsync(first, manager);

        // Second process: a fresh context with no page text in memory resumes from the checkpoint.
        using var second = new Harness(ResearchMode.Fixed, rounds: 0);
        ResearchState? output = null;
        await using (var resumed = await InProcessExecution.ResumeStreamingAsync(ResearchWorkflow.Build(second.Context), afterScore, manager, CancellationToken.None))
        {
            await foreach (var evt in resumed.WatchStreamAsync())
            {
                if (evt is WorkflowOutputEvent { Data: ResearchState s })
                {
                    output = s;
                    break;
                }

                Assert.False(evt is WorkflowErrorEvent or ExecutorFailedEvent, evt.ToString());
            }
        }

        Assert.NotNull(output?.Report);
        Assert.Empty(second.Search.Queries);       // no searching again: it resumed after search
        Assert.True(second.Reader.Calls > 0);      // pages were read again for extraction
        first.ExtractGate!.TrySetResult();
    }

    // Runs the workflow until the sources are scored, takes the checkpoint of the step that follows, then stops the run (the "first process" of a resume).
    private static async Task<CheckpointInfo> RunUntilScoredThenCancelAsync(Harness first, CheckpointManager manager)
    {
        CheckpointInfo? afterScore = null;
        var sawScore = false;
        await using (var run = await InProcessExecution.RunStreamingAsync(ResearchWorkflow.Build(first.Context), first.Initial, manager, first.Context.RunId))
        {
            await foreach (var evt in run.WatchStreamAsync())
            {
                if (evt is GannetWorkflowEvent { RunEvent: SourceScored })
                {
                    sawScore = true;
                }
                else if (evt is SuperStepCompletedEvent step && sawScore && afterScore is null)
                {
                    afterScore = step.CompletionInfo!.Checkpoint;
                    await run.CancelRunAsync();
                    break;
                }
            }
        }

        Assert.NotNull(afterScore);
        return afterScore;
    }

    // Fails the numbered write (1 is the first) and lets every other one through.
    private sealed class FailingPutBlobStore(IBlobStore inner, int failOn) : IBlobStore
    {
        private int puts;

        public Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct) =>
            Interlocked.Increment(ref puts) == failOn ? throw new IOException("the write failed") : inner.PutAsync(key, content, ct);

        public Task<byte[]?> GetAsync(string key, CancellationToken ct) => inner.GetAsync(key, ct);

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);

        public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    }

    // The checkpoint blob is written before the index entry that names it, so a failed write never leaves an index entry with no checkpoint behind it.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_failed_write_leaves_a_valid_index_and_the_next_write_works(int failingPut)
    {
        var store = new BlobCheckpointStore(new FailingPutBlobStore(new InMemoryBlobStore(), failingPut));
        var value = JsonDocument.Parse("""{"x":1}""").RootElement;

        await Assert.ThrowsAsync<IOException>(async () => await store.CreateCheckpointAsync("r_abcdefghijkm", value));

        // Whatever is in the index can be read back.
        foreach (var entry in await store.RetrieveIndexAsync("r_abcdefghijkm"))
        {
            Assert.Equal(1, (await store.RetrieveCheckpointAsync("r_abcdefghijkm", entry)).GetProperty("x").GetInt32());
        }

        // The index lock was let go, and the next write lands and is listed.
        var next = await store.CreateCheckpointAsync("r_abcdefghijkm", value);
        Assert.Contains(next, await store.RetrieveIndexAsync("r_abcdefghijkm"));
        Assert.Equal(1, (await store.RetrieveCheckpointAsync("r_abcdefghijkm", next)).GetProperty("x").GetInt32());
    }

    [Fact]
    public async Task Resumed_run_stops_when_the_run_is_cancelled()
    {
        var blobs = new InMemoryBlobStore();
        var manager = BlobCheckpointStore.CreateManager(blobs);

        using var first = new Harness(ResearchMode.Fixed, rounds: 0) { ExtractGate = new TaskCompletionSource() };
        var afterScore = await RunUntilScoredThenCancelAsync(first, manager);

        using var cts = new CancellationTokenSource();
        using var second = new Harness(ResearchMode.Fixed, rounds: 0, runCancellation: cts.Token) { ExtractGate = new TaskCompletionSource() };
        ResearchState? output = null;
        var watch = Task.Run(async () =>
        {
            await using var resumed = await InProcessExecution.ResumeStreamingAsync(ResearchWorkflow.Build(second.Context), afterScore, manager, CancellationToken.None);
            await foreach (var evt in resumed.WatchStreamAsync())
            {
                if (evt is WorkflowOutputEvent { Data: ResearchState s })
                {
                    output = s;
                }
            }
        });

        // The fake reader signals its first call, so there is nothing to poll.
        await second.Reader.FirstCall.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(second.Reader.Calls > 0, "Extraction never started.");
        await cts.CancelAsync();
        await watch.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(output);
        first.ExtractGate!.TrySetResult();
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Checkpoints_never_hold_page_text_or_snippets(string kind)
    {
        var blobs = NewStore(kind);
        using var h = new Harness(ResearchMode.Fixed, rounds: 1);
        await using (var run = await InProcessExecution.RunStreamingAsync(ResearchWorkflow.Build(h.Context), h.Initial, BlobCheckpointStore.CreateManager(blobs), h.Context.RunId))
        {
            await foreach (var evt in run.WatchStreamAsync())
            {
                if (evt is WorkflowOutputEvent)
                {
                    break;
                }
            }
        }

        var keys = await blobs.ListAsync("checkpoints/", CancellationToken.None);
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            var text = Encoding.UTF8.GetString((await blobs.GetAsync(key, CancellationToken.None))!);
            Assert.DoesNotContain(ScriptedResearch.PageSentinel, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Text of https://", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Snippet for", text, StringComparison.Ordinal);
        }
    }
}
