using System.Text;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Services;
using Gannet.Core.Storage;
using Gannet.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Gannet.Core.Tests.Storage;

public class RunStoreTests
{
    private readonly InMemoryBlobStore blobs = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 21, 9, 0, 0, TimeSpan.Zero));

    private RunStore Store() => new(blobs, time);

    private static RunRecord Run(string owner, string question, RunStatus status, DateTimeOffset created) => new()
    {
        Id = RunIds.New(),
        Owner = owner,
        Question = question,
        Request = new ResearchRequest { Question = question, Owner = owner, MainModel = "m", Search = "s" },
        Status = status,
        CreatedAt = created,
    };

    private static void CollectPropertyNames(JsonElement element, HashSet<string> names)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    names.Add(property.Name);
                    CollectPropertyNames(property.Value, names);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectPropertyNames(item, names);
                }

                break;
            default:
                break;
        }
    }

    [Fact]
    public async Task Save_get_and_list_newest_first_for_one_owner()
    {
        var store = Store();
        var older = Run("owner@example.com", "First?", RunStatus.Completed, time.GetUtcNow().AddHours(-2));
        var newer = Run("owner@example.com", "Second?", RunStatus.Running, time.GetUtcNow());
        var other = Run("someone@example.com", "Theirs?", RunStatus.Completed, time.GetUtcNow());
        foreach (var r in new[] { older, newer, other })
        {
            await store.SaveAsync(r, CancellationToken.None);
        }

        Assert.Equal("Second?", (await store.GetAsync(newer.Id, CancellationToken.None))!.Question);
        Assert.Equal([newer.Id, older.Id], (await store.ListAsync("owner@example.com", CancellationToken.None)).Select(s => s.Id));
        Assert.Equal(3, (await store.ListAsync(null, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Invalid_id_returns_null_without_reading()
    {
        Assert.Null(await Store().GetAsync("../runs/index", CancellationToken.None));
        Assert.Equal(0, blobs.Reads);
    }

    [Fact]
    public async Task Events_are_saved_without_transient_ones_and_read_back()
    {
        var store = Store();
        var run = Run("local", "Q?", RunStatus.Running, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);
        RunEvent[] events = [new SectionStarted(0, 1, "Intro"), new SectionDelta(0, "partial"), new SectionWritten(0, "Intro", 7)];

        await store.SaveEventsAsync(run.Id, events, CancellationToken.None);
        var back = await store.GetEventsAsync(run.Id, CancellationToken.None);

        Assert.Equal(2, back.Count);
        Assert.IsType<SectionStarted>(back[0]);
        Assert.IsType<SectionWritten>(back[1]);
    }

    [Fact]
    public async Task A_bad_line_in_the_event_log_is_skipped()
    {
        var store = Store();
        var run = Run("local", "Q?", RunStatus.Running, time.GetUtcNow());
        var good = JsonSerializer.Serialize<RunEvent>(new SectionWritten(0, "Intro", 7), GannetJson.Options);
        var text = good + "\n" + "{\"type\":\"from-a-newer-version\",\"at\":\"2026-10-21T09:00:00Z\"}\n" + "not json at all\n" + good[..(good.Length / 2)];
        await blobs.PutAsync($"runs/{run.Id}/events.jsonl", Encoding.UTF8.GetBytes(text), CancellationToken.None);

        var back = await store.GetEventsAsync(run.Id, CancellationToken.None);

        var only = Assert.Single(back);
        Assert.IsType<SectionWritten>(only);
    }

    [Fact]
    public async Task Delete_removes_the_run_its_events_and_its_checkpoints()
    {
        var store = Store();
        var run = Run("local", "Q?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);
        await store.SaveEventsAsync(run.Id, [new RunFinished(RunStatus.Completed, null)], CancellationToken.None);
        await blobs.PutAsync($"checkpoints/{run.Id}/index.json", new byte[] { 1 }, CancellationToken.None);

        await store.DeleteAsync(run.Id, CancellationToken.None);

        Assert.Null(await store.GetAsync(run.Id, CancellationToken.None));
        Assert.Empty(await blobs.ListAsync($"runs/{run.Id}/", CancellationToken.None));
        Assert.Empty(await blobs.ListAsync($"checkpoints/{run.Id}/", CancellationToken.None));
        Assert.Empty(await store.ListAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task FindPrevious_matches_normalised_question()
    {
        var store = Store();
        var done = Run("owner@example.com", "What is X?", RunStatus.Completed, time.GetUtcNow().AddDays(-2));
        var failed = Run("owner@example.com", "what is x", RunStatus.Failed, time.GetUtcNow().AddDays(-1));
        var theirs = Run("other@example.com", "What is X?", RunStatus.Completed, time.GetUtcNow());
        foreach (var r in new[] { done, failed, theirs })
        {
            await store.SaveAsync(r, CancellationToken.None);
        }

        var found = await store.FindPreviousAsync("owner@example.com", "  what IS   x ", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(done.Id, found.Id);
        Assert.Null(await store.FindPreviousAsync("owner@example.com", "What is Y?", CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_saves_all_land_in_the_index()
    {
        var store = Store();
        var runs = Enumerable.Range(0, 20).Select(i => Run("local", $"Q{i}?", RunStatus.Completed, time.GetUtcNow().AddMinutes(i))).ToList();

        await Task.WhenAll(runs.Select(r => store.SaveAsync(r, CancellationToken.None)));

        var listed = await store.ListAsync(null, CancellationToken.None);
        Assert.Equal(20, listed.Count);
        Assert.Equal(runs.Select(r => r.Id).Order(StringComparer.Ordinal), listed.Select(s => s.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_saved_run_holds_no_page_text_properties()
    {
        var store = Store();
        var source = new Source(new SourceId(1), new Uri("https://example.com/a"), "A page", "search", "q", 0)
        {
            Score = new SourceScore(70, CredibilityLevel.High, ["rule"]),
            Included = true,
            PageRead = true,
            Reader = "builtin",
        };
        var run = Run("local", "Q?", RunStatus.Completed, time.GetUtcNow()) with { Sources = [source], ReportMarkdown = "# Report" };

        await store.SaveAsync(run, CancellationToken.None);

        var json = Encoding.UTF8.GetString((await blobs.GetAsync($"runs/{run.Id}/run.json", CancellationToken.None))!);
        using var document = JsonDocument.Parse(json);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectPropertyNames(document.RootElement, names);
        Assert.Contains("sources", names);
        Assert.DoesNotContain("text", names);
        Assert.DoesNotContain("snippet", names);
        Assert.DoesNotContain("content", names);
        Assert.DoesNotContain("pageText", names);
        Assert.DoesNotContain("body", names);
        Assert.DoesNotContain("excerpt", names);
        Assert.DoesNotContain("html", names);
        Assert.DoesNotContain("markdownPage", names);
    }

    [Fact]
    public async Task A_corrupt_index_is_rebuilt_from_the_run_records()
    {
        var store = Store();
        var kept = Run("owner@example.com", "Kept?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(kept, CancellationToken.None);
        await blobs.PutAsync("runs/index.json", Encoding.UTF8.GetBytes("{ not json"), CancellationToken.None);

        var listed = await store.ListAsync("owner@example.com", CancellationToken.None);

        Assert.Equal([kept.Id], listed.Select(s => s.Id));
    }

    [Fact]
    public async Task A_corrupt_index_does_not_stop_save_or_find_previous()
    {
        var store = Store();
        var first = Run("owner@example.com", "What is X?", RunStatus.Completed, time.GetUtcNow().AddHours(-1));
        await store.SaveAsync(first, CancellationToken.None);
        await blobs.PutAsync("runs/index.json", Encoding.UTF8.GetBytes("[1, 2"), CancellationToken.None);

        var found = await store.FindPreviousAsync("owner@example.com", "what is x", CancellationToken.None);
        Assert.Equal(first.Id, found?.Id);

        await blobs.PutAsync("runs/index.json", Encoding.UTF8.GetBytes("garbage"), CancellationToken.None);
        var second = Run("owner@example.com", "Next?", RunStatus.Running, time.GetUtcNow());
        await store.SaveAsync(second, CancellationToken.None);

        Assert.Equal([second.Id, first.Id], (await store.ListAsync(null, CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task Rebuild_picks_up_orphan_runs_and_skips_unreadable_ones()
    {
        var store = Store();
        var indexed = Run("local", "Indexed?", RunStatus.Completed, time.GetUtcNow());
        var orphan = Run("local", "Orphan?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await store.SaveAsync(indexed, CancellationToken.None);
        await blobs.PutAsync($"runs/{orphan.Id}/run.json", JsonSerializer.SerializeToUtf8Bytes(orphan, GannetJson.Options), CancellationToken.None);
        await blobs.PutAsync($"runs/{RunIds.New()}/run.json", Encoding.UTF8.GetBytes("{ broken"), CancellationToken.None);
        await blobs.PutAsync($"runs/{RunIds.New()}/events.jsonl", Encoding.UTF8.GetBytes("x"), CancellationToken.None);
        // Since the index repairs itself, a listing already finds the orphan; an explicit rebuild gives the same answer.
        Assert.Equal([orphan.Id, indexed.Id], (await store.ListAsync(null, CancellationToken.None)).Select(s => s.Id));

        await store.RebuildIndexAsync(CancellationToken.None);

        Assert.Equal([orphan.Id, indexed.Id], (await store.ListAsync(null, CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task A_missing_index_is_rebuilt_from_the_run_records()
    {
        var store = Store();
        var first = Run("local", "One?", RunStatus.Completed, time.GetUtcNow());
        var second = Run("local", "Two?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await store.SaveAsync(first, CancellationToken.None);
        await store.SaveAsync(second, CancellationToken.None);
        await blobs.DeleteAsync("runs/index.json", CancellationToken.None);

        var listed = await store.ListAsync(null, CancellationToken.None);

        Assert.Equal([second.Id, first.Id], listed.Select(s => s.Id));
        Assert.NotNull(await blobs.GetAsync("runs/index.json", CancellationToken.None));
    }

    [Fact]
    public async Task An_empty_store_is_rebuilt_once_and_then_has_an_index()
    {
        var counting = new CountingBlobStore(blobs);
        var store = new RunStore(counting, time);

        Assert.Empty(await store.ListAsync(null, CancellationToken.None));
        Assert.Equal(1, counting.Scans);
        Assert.NotNull(await blobs.GetAsync("runs/index.json", CancellationToken.None));

        // Later loads in the same 30 seconds list nothing. After that, one load lists runs/ once to look for runs
        // the index lost, and never rebuilds an index that is whole.
        Assert.Empty(await store.ListAsync(null, CancellationToken.None));
        Assert.Equal(1, counting.Scans);
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.Empty(await store.ListAsync(null, CancellationToken.None));
        Assert.Equal(2, counting.Scans);
        Assert.Empty(await store.ListAsync(null, CancellationToken.None));
        Assert.Equal(2, counting.Scans);
    }

    [Fact]
    public async Task The_lost_run_check_uses_the_monotonic_clock_so_a_clock_set_backwards_does_not_stall_it()
    {
        var counting = new CountingBlobStore(blobs);
        var shifted = new BackwardsClock(time);
        var store = new RunStore(counting, shifted);
        await store.SaveAsync(Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow()), CancellationToken.None);
        await store.ListAsync(null, CancellationToken.None);
        var scansBefore = counting.Scans;

        time.Advance(TimeSpan.FromSeconds(31));
        shifted.Back = TimeSpan.FromHours(1); // wall time jumps back; the monotonic timestamp keeps its 31 s
        await store.ListAsync(null, CancellationToken.None);
        Assert.Equal(1, counting.Scans - scansBefore);
    }

    [Fact]
    public async Task An_explicit_rebuild_counts_as_the_lost_run_check()
    {
        var counting = new CountingBlobStore(blobs);
        var store = new RunStore(counting, time);
        await store.SaveAsync(Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow()), CancellationToken.None);
        var scansBefore = counting.Scans;

        await store.RebuildIndexAsync(CancellationToken.None);
        await store.ListAsync("local", CancellationToken.None);
        Assert.Equal(1, counting.Scans - scansBefore);
    }

    [Fact]
    public async Task Rebuild_skips_a_record_that_cannot_be_read_safely()
    {
        var root = Path.Combine(Path.GetTempPath(), "gannet-runs-" + Guid.NewGuid().ToString("N"));
        var outside = Path.Combine(Path.GetTempPath(), "gannet-outside-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RunStore(new LocalDiskBlobStore(root), time);
            var good = Run("local", "Good?", RunStatus.Completed, time.GetUtcNow());
            await store.SaveAsync(good, CancellationToken.None);
            var linked = RunIds.New();
            Directory.CreateDirectory(Path.Combine(root, "runs", linked));
            await File.WriteAllTextAsync(outside, "{}");
            try
            {
                File.CreateSymbolicLink(Path.Combine(root, "runs", linked, "run.json"), outside);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                return; // creating symlinks is not permitted here
            }

            await store.RebuildIndexAsync(CancellationToken.None);

            Assert.Equal([good.Id], (await store.ListAsync(null, CancellationToken.None)).Select(s => s.Id));
        }
        finally
        {
            File.Delete(outside);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task An_index_of_the_wrong_shape_is_rebuilt()
    {
        var store = Store();
        var run = Run("local", "Q?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);
        await blobs.PutAsync("runs/index.json", Encoding.UTF8.GetBytes("{\"a\":1}"), CancellationToken.None);

        Assert.Equal([run.Id], (await store.ListAsync(null, CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task Concurrent_saves_of_one_run_leave_the_index_and_run_record_in_step()
    {
        var store = new RunStore(new YieldingBlobStore(blobs), time);
        for (var i = 0; i < 60; i++)
        {
            var id = RunIds.New();
            var running = Run("local", "Q?", RunStatus.Running, time.GetUtcNow()) with { Id = id };
            var done = running with { Status = RunStatus.Completed };

            await Task.WhenAll(store.SaveAsync(running, CancellationToken.None), store.SaveAsync(done, CancellationToken.None));

            var saved = await store.GetAsync(id, CancellationToken.None);
            var indexed = (await store.ListAsync(null, CancellationToken.None)).Single(s => s.Id == id);
            Assert.Equal(saved!.Status, indexed.Status);
        }
    }

    [Fact]
    public async Task FindPrevious_normalises_the_stored_question_at_lookup()
    {
        var store = Store();
        var run = Run("owner@example.com", "What is X?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);
        var stale = new RunSummary(run.Id, run.Owner, run.Question, "an-older-normalisation", run.Status, run.CreatedAt, null);
        await blobs.PutAsync("runs/index.json", JsonSerializer.SerializeToUtf8Bytes(new[] { stale }, GannetJson.Options), CancellationToken.None);

        var found = await store.FindPreviousAsync("owner@example.com", "what is x", CancellationToken.None);

        Assert.Equal(run.Id, found?.Id);
    }

    [Fact]
    public async Task Owners_match_without_regard_to_case()
    {
        var store = Store();
        var run = Run("Owner@Example.com", "What is X?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);

        Assert.Single(await store.ListAsync("owner@example.com", CancellationToken.None));
        Assert.Equal(run.Id, (await store.FindPreviousAsync("OWNER@example.com", "what is x", CancellationToken.None))?.Id);
        Assert.Empty(await store.ListAsync("other@example.com", CancellationToken.None));
    }

    [Theory]
    [InlineData("r_aaaaaaaaaaaa\n")]
    [InlineData("r_aaaaaaaaaaaaa")]
    [InlineData("")]
    public async Task Malformed_ids_are_invalid_and_never_read(string id)
    {
        Assert.False(RunIds.IsValid(id));
        Assert.Null(await Store().GetAsync(id, CancellationToken.None));
        Assert.Equal(0, blobs.Reads);
    }

    [Fact]
    public async Task Every_concrete_event_type_round_trips_and_transient_ones_are_not_saved()
    {
        var store = Store();
        var run = Run("local", "Q?", RunStatus.Running, time.GetUtcNow());
        var id = new SourceId(1);
        var url = new Uri("https://example.com/a");
        var query = new PlannedQuery("q", "why");
        RunEvent[] events =
        [
            new RunStarted(ResearchMode.Agent, "m", "f", "s", ["builtin"], false),
            new PlanReady(new ResearchPlan("t", ["o"], [query], ["i"])),
            new SearchStarted(0, "q", "r"),
            new SearchResults(0, "q", [new SourceRef(id, "T", url)]),
            new SearchFailed(0, "q", "svc", "failed", "m"),
            new PageReadStarted(id, url),
            new PageRead(id, "builtin", 10),
            new PageReadFailed(id, "builtin", "failed", "m"),
            new SourceScored(id, 50, CredibilityLevel.Medium, true, ["rule"]),
            new FindingsExtracted(id, ["f"]),
            new GapChecked(0, ["g"], [query], true),
            new SectionStarted(0, 1, "T"),
            new SectionDelta(0, "partial"),
            new SectionWritten(0, "T", 5),
            new CitationRemoved("T", "S9", "unknown"),
            new ModelUsage("write", "m", 1, 2),
            new ReportReady(1.0, 1),
            new RunFinished(RunStatus.Completed, null),
            new ChatEntry("e1", ChatLane.Plan, "c", "C", ChatEntryKind.Reply, "redacted"),
            new ChatEntryLive("e1", ChatLane.Plan, "c", "C", ChatEntryKind.Reply, "full"),
        ];
        var concrete = typeof(RunEvent).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(RunEvent)) && !t.IsAbstract).ToHashSet();
        Assert.Equal(concrete, events.Select(e => e.GetType()).ToHashSet());

        await store.SaveEventsAsync(run.Id, events, CancellationToken.None);
        var back = await store.GetEventsAsync(run.Id, CancellationToken.None);

        var expected = events.Where(e => e is not ITransientEvent).Select(e => e.GetType()).ToList();
        Assert.Equal(expected, back.Select(e => e.GetType()).ToList());
        Assert.DoesNotContain(back, e => e is ITransientEvent);
    }

    [Theory]
    [InlineData("  What is X?  ", "what is x")]
    [InlineData("WHAT\tis\n\nx!!", "what is x")]
    [InlineData("Café prices?", "café prices")]
    public void Normaliser_lowers_collapses_and_trims_end_punctuation(string input, string expected)
    {
        Assert.Equal(expected, QuestionNormaliser.Normalise(input));
    }

    [Fact]
    public void Run_ids_are_valid_and_unique()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => RunIds.New()).ToList();
        Assert.All(ids, id => Assert.True(RunIds.IsValid(id)));
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.False(RunIds.IsValid("r_ABC"));
        Assert.False(RunIds.IsValid("../x"));
    }

    /// <summary>Delays every read and write, before and after it lands, by a yield, so concurrent saves interleave as they would over a network.</summary>
    private sealed class YieldingBlobStore(IBlobStore inner) : IBlobStore
    {
        public async Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct)
        {
            await Task.Yield();
            await inner.PutAsync(key, content, ct);
            await Task.Yield();
        }

        public async Task<byte[]?> GetAsync(string key, CancellationToken ct)
        {
            await Task.Yield();
            return await inner.GetAsync(key, ct);
        }

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);

        public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    }

    private sealed class CountingBlobStore(IBlobStore inner) : IBlobStore
    {
        private int scans;
        private int indexWrites;

        public int Scans => Volatile.Read(ref scans);

        public int IndexWrites => Volatile.Read(ref indexWrites);

        public Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct)
        {
            if (key == "runs/index.json")
            {
                Interlocked.Increment(ref indexWrites);
            }

            return inner.PutAsync(key, content, ct);
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken ct) => inner.GetAsync(key, ct);

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct)
        {
            if (prefix == "runs/")
            {
                Interlocked.Increment(ref scans);
            }

            return inner.ListAsync(prefix, ct);
        }

        public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[1, 2]")]
    [InlineData("{\"id\": 5}")]
    public async Task A_damaged_run_file_reads_as_null(string json)
    {
        var id = RunIds.New();
        await blobs.PutAsync($"runs/{id}/run.json", Encoding.UTF8.GetBytes(json), CancellationToken.None);
        Assert.Null(await Store().GetAsync(id, CancellationToken.None));
    }

    [Fact]
    public async Task List_repairs_an_index_that_lost_a_run()
    {
        var store = Store();
        var kept = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        var lost = Run("local", "Lost?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await store.SaveAsync(kept, CancellationToken.None);
        await store.SaveAsync(lost, CancellationToken.None);

        // Another process overwrote the index with its own older copy.
        await blobs.PutAsync("runs/index.json", JsonSerializer.SerializeToUtf8Bytes(new[] { RunSummary.From(kept) }, GannetJson.Options), CancellationToken.None);

        Assert.Equal([lost.Id, kept.Id], (await store.ListAsync("local", CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task A_run_saved_by_a_second_store_on_the_same_root_shows_in_the_first()
    {
        var first = Store();
        var second = Store();
        var early = Run("local", "Early?", RunStatus.Completed, time.GetUtcNow());
        await first.SaveAsync(early, CancellationToken.None);
        Assert.Single(await first.ListAsync("local", CancellationToken.None));

        var late = Run("local", "Late?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await second.SaveAsync(late, CancellationToken.None);
        // The second store's save also races the first store's view: put the first store's index back.
        await blobs.PutAsync("runs/index.json", JsonSerializer.SerializeToUtf8Bytes(new[] { RunSummary.From(early) }, GannetJson.Options), CancellationToken.None);

        // The lost-run check runs at most once every 30 seconds.
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal([late.Id, early.Id], (await first.ListAsync("local", CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task A_damaged_run_file_is_skipped_when_the_index_repairs()
    {
        var store = Store();
        var kept = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(kept, CancellationToken.None);
        var other = Run("local", "Other?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await blobs.PutAsync($"runs/{other.Id}/run.json", Encoding.UTF8.GetBytes("{ not json"), CancellationToken.None);

        Assert.Equal([kept.Id], (await store.ListAsync("local", CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task Listing_runs_does_not_read_checkpoint_files()
    {
        var spy = new ReadSpy(blobs);
        var store = new RunStore(spy, time);
        var run = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(run, CancellationToken.None);
        await blobs.PutAsync($"checkpoints/{run.Id}/state.json", Encoding.UTF8.GetBytes("{}"), CancellationToken.None);
        await blobs.PutAsync("runs/index.json", Encoding.UTF8.GetBytes("[]"), CancellationToken.None);

        Assert.Single(await store.ListAsync("local", CancellationToken.None));
        Assert.DoesNotContain(spy.Read, k => k.StartsWith("checkpoints/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_damaged_run_file_does_not_make_every_later_list_rebuild()
    {
        var counting = new ReadSpy(blobs);
        var store = new RunStore(counting, time);
        var kept = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        await store.SaveAsync(kept, CancellationToken.None);
        var damaged = RunIds.New();
        await blobs.PutAsync($"runs/{damaged}/run.json", Encoding.UTF8.GetBytes("{ not json"), CancellationToken.None);

        Assert.Equal([kept.Id], (await store.ListAsync("local", CancellationToken.None)).Select(s => s.Id));

        counting.Read.Clear();
        counting.Written.Clear();
        Assert.Equal([kept.Id], (await store.ListAsync("local", CancellationToken.None)).Select(s => s.Id));

        Assert.DoesNotContain(counting.Read, k => k.EndsWith("/run.json", StringComparison.Ordinal));
        Assert.Empty(counting.Written);
    }

    [Fact]
    public async Task A_damaged_run_file_is_logged_once_with_its_id_and_none_of_its_content()
    {
        var log = new CapturingLogger();
        var store = new RunStore(blobs, time, log);
        var damaged = RunIds.New();
        await blobs.PutAsync($"runs/{damaged}/run.json", Encoding.UTF8.GetBytes("{ SECRET-FILE-CONTENT"), CancellationToken.None);

        await store.ListAsync("local", CancellationToken.None);
        await store.ListAsync("local", CancellationToken.None);

        var line = Assert.Single(log.Lines);
        Assert.Contains(damaged, line, StringComparison.Ordinal);
        Assert.Contains("could not be read", line, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-FILE-CONTENT", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_run_store_resolved_from_the_container_gets_the_logger()
    {
        var log = new CapturingLogger();
        var services = new ServiceCollection();
        services.AddSingleton<ILogger<RunStore>>(log);
        services.AddGannetCore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Gannet:Storage:Path"] = Path.Combine(Path.GetTempPath(), "gannet-di-" + Guid.NewGuid().ToString("N")) }).Build());
        services.AddSingleton<IBlobStore>(blobs);
        using var provider = services.BuildServiceProvider();
        var damaged = RunIds.New();
        await blobs.PutAsync($"runs/{damaged}/run.json", Encoding.UTF8.GetBytes("{ bad"), CancellationToken.None);

        await provider.GetRequiredService<IRunStore>().ListAsync("local", CancellationToken.None);

        Assert.Contains(damaged, Assert.Single(log.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_run_store_works_when_no_logging_is_registered()
    {
        var services = new ServiceCollection();
        services.AddGannetCore(new ConfigurationBuilder().Build());
        services.AddSingleton<IBlobStore>(blobs);
        using var provider = services.BuildServiceProvider();
        await blobs.PutAsync($"runs/{RunIds.New()}/run.json", Encoding.UTF8.GetBytes("{ bad"), CancellationToken.None);

        Assert.Empty(await provider.GetRequiredService<IRunStore>().ListAsync("local", CancellationToken.None));
    }

    [Fact]
    public async Task Ten_concurrent_lists_over_a_lost_run_list_the_folder_twice_and_write_the_index_once()
    {
        var counting = new CountingBlobStore(blobs);
        var store = new RunStore(counting, time);
        var kept = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        var lost = Run("local", "Lost?", RunStatus.Completed, time.GetUtcNow().AddMinutes(1));
        await store.SaveAsync(kept, CancellationToken.None);
        await store.SaveAsync(lost, CancellationToken.None);
        await blobs.PutAsync("runs/index.json", JsonSerializer.SerializeToUtf8Bytes(new[] { RunSummary.From(kept) }, GannetJson.Options), CancellationToken.None);
        var scansBefore = counting.Scans;
        var writesBefore = counting.IndexWrites;

        var lists = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.ListAsync("local", CancellationToken.None)));

        Assert.All(lists, l => Assert.Equal([lost.Id, kept.Id], l.Select(s => s.Id)));
        Assert.True(counting.Scans - scansBefore <= 2, $"listed the folder {counting.Scans - scansBefore} times");
        Assert.Equal(1, counting.IndexWrites - writesBefore);
    }

    [Fact]
    public async Task Ten_concurrent_lists_with_no_lost_run_list_the_folder_once_and_the_clock_allows_the_next_check()
    {
        var counting = new CountingBlobStore(blobs);
        var store = new RunStore(counting, time);
        await store.SaveAsync(Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow()), CancellationToken.None);
        var scansBefore = counting.Scans;

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.ListAsync("local", CancellationToken.None)));
        Assert.Equal(1, counting.Scans - scansBefore);

        await store.ListAsync("local", CancellationToken.None);
        Assert.Equal(1, counting.Scans - scansBefore);

        time.Advance(TimeSpan.FromSeconds(31));
        await store.ListAsync("local", CancellationToken.None);
        Assert.Equal(2, counting.Scans - scansBefore);
    }

    [Fact]
    public async Task An_oversized_record_is_left_out_of_the_rebuild_and_the_rest_are_listed()
    {
        var kept = Run("local", "Kept?", RunStatus.Completed, time.GetUtcNow());
        await Store().SaveAsync(kept, CancellationToken.None);
        var big = RunIds.New();
        await blobs.PutAsync($"runs/{big}/run.json", Encoding.UTF8.GetBytes("{}"), CancellationToken.None);
        await blobs.DeleteAsync("runs/index.json", CancellationToken.None);
        var store = new RunStore(new FailingGetBlobStore(blobs, $"runs/{big}/run.json", new BlobTooLargeException("S3", "too large")), time);

        Assert.Equal([kept.Id], (await store.ListAsync("local", CancellationToken.None)).Select(s => s.Id));
    }

    [Fact]
    public async Task Any_other_service_failure_still_aborts_the_rebuild()
    {
        var bad = RunIds.New();
        await blobs.PutAsync($"runs/{bad}/run.json", Encoding.UTF8.GetBytes("{}"), CancellationToken.None);
        var store = new RunStore(new FailingGetBlobStore(blobs, $"runs/{bad}/run.json", new ServiceFailedException("S3", "down")), time);

        await Assert.ThrowsAsync<ServiceFailedException>(() => store.ListAsync("local", CancellationToken.None));
    }

    private sealed class FailingGetBlobStore(IBlobStore inner, string key, Exception error) : IBlobStore
    {
        public Task PutAsync(string k, ReadOnlyMemory<byte> content, CancellationToken ct) => inner.PutAsync(k, content, ct);

        public Task<byte[]?> GetAsync(string k, CancellationToken ct) => k == key ? Task.FromException<byte[]?>(error) : inner.GetAsync(k, ct);

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);

        public Task DeleteAsync(string k, CancellationToken ct) => inner.DeleteAsync(k, ct);
    }

    private sealed class CapturingLogger : ILogger<RunStore>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private sealed class ReadSpy(IBlobStore inner) : IBlobStore
    {
        public List<string> Read { get; } = [];

        public List<string> Written { get; } = [];

        public Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct)
        {
            Written.Add(key);
            return inner.PutAsync(key, content, ct);
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken ct)
        {
            Read.Add(key);
            return inner.GetAsync(key, ct);
        }

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);

        public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);
    }

    /// <summary>A clock whose UTC can be set behind the inner one while its monotonic timestamp keeps advancing.</summary>
    private sealed class BackwardsClock(FakeTimeProvider inner) : TimeProvider
    {
        public TimeSpan Back { get; set; }

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow() - Back;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override long TimestampFrequency => inner.TimestampFrequency;
    }
}

