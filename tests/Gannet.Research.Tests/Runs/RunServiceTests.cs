using System.Text;
using System.Text.Json;
using Gannet.Core.Configuration;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Core.Storage;
using Gannet.Research.Prompts;
using Gannet.Research.Runs;
using Gannet.Research.Tests.Workflow;
using Gannet.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Tests.Runs;

public sealed class RunServiceTests : IAsyncDisposable
{
    // A failure test waits for a state, not for a time. The limit only ends a hung test, so it is generous.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly FreezableBlobStore blobs = new(new InMemoryBlobStore());
    private readonly List<RunHost> hosts = [];
    private readonly List<Harness> harnesses = [];

    private (RunService Service, RunHost Host, Harness Harness) Start(int maxConcurrent = 2, int rounds = 0, TaskCompletionSource? extractGate = null, bool agentCapable = false, bool resumeOnStart = true, ILogger<RunService>? log = null)
    {
        var h = new Harness(ResearchMode.Fixed, rounds) { ExtractGate = extractGate };
        harnesses.Add(h);
        var options = Options.Create(new GannetOptions
        {
            Runs = new RunsOptions { MaxConcurrent = maxConcurrent, ResumeOnStart = resumeOnStart },
            Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = rounds, MaxSections = 4 },
        });
        var store = new RunStore(blobs, TimeProvider.System);
        var factory = new FakeChatClientFactory(h.Model, agentCapable ? new ModelCapabilities(32768, true) : new ModelCapabilities(8192, false)); // fixed mode unless asked
        var catalog = new FakeServiceCatalog(h.Search, h.Reader);
        var runner = new ResearchRunner(factory, catalog, new CredibilityScorer(CredibilityRules.LoadDefault()), new PromptLibrary(null), blobs, options, TimeProvider.System);
        var service = new RunService(store, runner, blobs, TimeProvider.System, log ?? NullLogger<RunService>.Instance);
        var host = new RunHost(service, store, options, NullLogger<RunHost>.Instance);
        hosts.Add(host);
        return (service, host, h);
    }

    private static ResearchRequest Request(string owner = "owner@example.com", string question = "How do gannets dive?", int rounds = 0) =>
        new() { Question = question, Owner = owner, MainModel = "scripted", Search = "fake", Readers = ["builtin"], Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = rounds, MaxSections = 4 } };

    /// <summary>A blob store that can be told the process has died: while frozen, writes and deletes are silently lost.</summary>
    private sealed class FreezableBlobStore(IBlobStore inner) : IBlobStore
    {
        public bool Frozen { get; set; }

        /// <summary>Every step-progress key written, so a test can show there was something to clean up.</summary>
        public System.Collections.Concurrent.ConcurrentBag<string> ProgressWrites { get; } = [];

        /// <summary>When set, reading a checkpoint blob (not its index) throws this, like a storage fault.</summary>
        public Func<Exception>? CheckpointReadFault { get; set; }

        /// <summary>Called before each write, so a test can look at the world at that moment.</summary>
        public Func<string, ReadOnlyMemory<byte>, Task>? BeforePut { get; set; }

        public async Task PutAsync(string key, ReadOnlyMemory<byte> content, CancellationToken ct)
        {
            if (key.Contains("/progress/", StringComparison.Ordinal))
            {
                ProgressWrites.Add(key);
            }

            if (BeforePut is { } hook)
            {
                await hook(key, content);
            }

            if (!Frozen)
            {
                await inner.PutAsync(key, content, ct);
            }
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken ct) =>
            CheckpointReadFault is { } fault && key.StartsWith("checkpoints/", StringComparison.Ordinal) && !key.EndsWith("index.json", StringComparison.Ordinal)
                ? throw fault()
                : inner.GetAsync(key, ct);

        public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);

        public Task DeleteAsync(string key, CancellationToken ct) => Frozen ? Task.CompletedTask : inner.DeleteAsync(key, ct);
    }

    // Waits on the run's own change signal (the one WaitAsync uses), so there is no polling. The limit is a hang guard only: it never decides a result.
    private static async Task<RunRecord> UntilAsync(RunService service, string id, Func<RunRecord, bool> done)
    {
        using var limit = new CancellationTokenSource(Limit);
        var run = await service.GetAsync(id, Caller.Local, CancellationToken.None);
        while (run is null || !done(run))
        {
            try
            {
                var view = await service.WaitAsync(id, Caller.Local, Limit, limit.Token);
                run = view?.Run ?? run;

                // A run that is not live returns at once; give the other work a turn rather than spin on it.
                await Task.Yield();
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                throw new TimeoutException($"Run {id} did not reach the expected state (last status {run?.Status}).");
            }
        }

        return run;
    }

    /// <summary>
    /// Waits until the stream has delivered everything the run emitted before it blocked in the extract step. The model's
    /// call can start before the events ahead of it are read back, and the stream keeps its order, so the last of them
    /// is each included source's read chat input (there are fewer sources than the model concurrency, so all of them start).
    /// </summary>
    private static async Task SettledAtExtractAsync(RunService service, string id)
    {
        var seen = new List<RunEvent>();
        using var limit = new CancellationTokenSource(Limit);
        await foreach (var e in service.WatchAsync(id, Caller.Local, limit.Token))
        {
            seen.Add(e);
            var included = seen.OfType<SourceScored>().Where(s => s.Included).Select(s => s.Source).ToList();
            if (included.Count > 0 && included.All(source => seen.Any(x => x is ChatEntry { Kind: ChatEntryKind.Input } entry && entry.Chat == $"read-{source}")))
            {
                return;
            }
        }

        throw new InvalidOperationException($"Run {id} ended before it reached the extract step.");
    }

    private async Task<string> TextAsync(string key) => Encoding.UTF8.GetString((await blobs.GetAsync(key, CancellationToken.None))!);

    private Task<IReadOnlyList<RunEvent>> SavedEventsAsync(string id) => new RunStore(blobs, TimeProvider.System).GetEventsAsync(id, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        foreach (var host in hosts)
        {
            await host.StopAsync(CancellationToken.None);
        }

        foreach (var h in harnesses)
        {
            h.Dispose();
        }
    }

    [Fact]
    public async Task A_run_completes_and_saves_its_report_events_and_no_checkpoints()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        var done = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        Assert.Contains("[1]", done.ReportMarkdown, StringComparison.Ordinal);
        Assert.Equal(ResearchMode.Fixed, done.Mode);
        Assert.NotEmpty(done.Sources);
        Assert.True(done.Usage.Calls > 0);
        Assert.Contains(await service.WatchAsync(started.Id, Caller.Local, CancellationToken.None).ToListAsync(), e => e is RunFinished { Status: RunStatus.Completed });
        Assert.NotEmpty(blobs.ProgressWrites);   // there was step progress, and it is gone with the checkpoints
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
    }

    [Fact]
    public async Task A_finished_runs_citation_offsets_are_saved_and_survive_the_stores_json_round_trip()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        // Read straight from the store: the record as it was written to and parsed from JSON.
        var saved = await new RunStore(blobs, TimeProvider.System).GetAsync(started.Id, CancellationToken.None);
        Assert.NotNull(saved?.CitationOffsets);
        Assert.NotEmpty(saved.CitationOffsets);
        Assert.All(saved.CitationOffsets, at => Assert.Matches(@"^\[\d+\]", saved.ReportMarkdown!.Substring(at)));
    }

    [Fact]
    public async Task A_watcher_is_told_the_run_finished_only_after_its_record_says_so()
    {
        // The CLI reads the record the moment the stream reports RunFinished. If the record is saved after the event, it can still read Running.
        var (service, host, _) = Start();
        var finishedWhenRecordSaved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        blobs.BeforePut = async (key, content) =>
        {
            if (!key.EndsWith("/run.json", StringComparison.Ordinal) || !Encoding.UTF8.GetString(content.Span).Contains("\"completed\"", StringComparison.Ordinal))
            {
                return;
            }

            // A cancelled token still lets the stream hand over the history it has, then it stops where it would wait.
            using var stop = new CancellationTokenSource();
            await stop.CancelAsync();
            var id = key.Split('/')[1];
            var seen = new List<RunEvent>();
            try
            {
                await foreach (var e in service.WatchAsync(id, Caller.Local, stop.Token))
                {
                    seen.Add(e);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected: the history is done and the token is cancelled.
            }

            finishedWhenRecordSaved.TrySetResult(seen.Any(e => e is RunFinished) && seen.Any(e => e is RunStarted));
        };
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        Assert.False(await finishedWhenRecordSaved.Task.WaitAsync(Limit), "RunFinished was already in the stream before the record was saved as completed.");
        Assert.Contains(await service.WatchAsync(started.Id, Caller.Local, CancellationToken.None).ToListAsync(), e => e is RunFinished { Status: RunStatus.Completed });
    }

    [Fact]
    public async Task A_storage_fault_on_the_final_save_of_a_completed_run_is_logged_with_the_run_id_and_the_run_ends_failed()
    {
        var log = new CapturingLogger();
        var (service, host, _) = Start(log: log);
        var thrown = false;
        blobs.BeforePut = (key, content) =>
        {
            if (!thrown && key.EndsWith("/run.json", StringComparison.Ordinal) && Encoding.UTF8.GetString(content.Span).Contains("\"completed\"", StringComparison.Ordinal))
            {
                thrown = true;
                throw new IOException("SECRET-STORE-DETAIL");
            }

            return Task.CompletedTask;
        };
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        var done = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        Assert.Equal(RunStatus.Failed, done.Status);
        var line = Assert.Single(log.Lines, l => l.Contains("final save", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(started.Id, line, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-STORE-DETAIL", line, StringComparison.Ordinal);
        // The fault is not a research failure, so "Run ... failed" is not logged for it.
        Assert.DoesNotContain(log.Lines, l => l.Contains($"Run {started.Id} failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_store_timeout_on_the_final_save_is_logged_as_a_final_save_fault_and_not_as_a_failed_run()
    {
        // A store's own HTTP timeout surfaces as TaskCanceledException, an OperationCanceledException, though no caller token was cancelled.
        var log = new CapturingLogger();
        var (service, host, _) = Start(log: log);
        var thrown = false;
        blobs.BeforePut = (key, content) =>
        {
            if (!thrown && key.EndsWith("/run.json", StringComparison.Ordinal) && Encoding.UTF8.GetString(content.Span).Contains("\"completed\"", StringComparison.Ordinal))
            {
                thrown = true;
                throw new TaskCanceledException("SECRET-STORE-TIMEOUT");
            }

            return Task.CompletedTask;
        };
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        var line = Assert.Single(log.Lines, l => l.Contains("final save", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(started.Id, line, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Lines, l => l.Contains($"Run {started.Id} failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_research_failure_logs_run_failed_and_no_final_save_message()
    {
        var log = new CapturingLogger();
        var (service, host, h) = Start(log: log);
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""");
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        Assert.Contains(log.Lines, l => l.Contains($"Run {started.Id} failed", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, l => l.Contains("final save", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class CapturingLogger : ILogger<RunService>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception));
    }

    [Fact]
    public async Task A_cancel_of_a_queued_run_whose_save_fails_still_ends_its_watchers()
    {
        var (service, _, _) = Start();   // the host is not started, so the run stays queued
        var started = await service.StartAsync(Request(), CancellationToken.None);
        using var hang = new CancellationTokenSource(Limit);
        var watcher = Task.Run(async () => await service.WatchAsync(started.Id, Caller.Local, hang.Token).ToListAsync(hang.Token), hang.Token);
        blobs.BeforePut = (key, _) => key.EndsWith("/events.jsonl", StringComparison.Ordinal) ? throw new IOException("the store failed") : Task.CompletedTask;

        await Assert.ThrowsAsync<IOException>(() => service.CancelAsync(started.Id, Caller.Local, CancellationToken.None));

        var seen = await watcher;   // ends because the run is finished with, not because the guard fired
        Assert.DoesNotContain(seen, e => e is RunFinished);
        Assert.False(hang.IsCancellationRequested);
    }

    [Fact]
    public async Task Another_owner_sees_nothing_and_an_admin_sees_everything()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(owner: "owner@example.com"), CancellationToken.None);

        var stranger = new Caller("someone@example.com", IsAdmin: false);
        Assert.Null(await service.GetAsync(started.Id, stranger, CancellationToken.None));
        Assert.Empty(await service.WatchAsync(started.Id, stranger, CancellationToken.None).ToListAsync());
        Assert.False(await service.CancelAsync(started.Id, stranger, CancellationToken.None));
        Assert.False(await service.ResumeAsync(started.Id, stranger, CancellationToken.None));
        Assert.Null(await service.WaitAsync(started.Id, stranger, TimeSpan.Zero, CancellationToken.None));
        Assert.False(await service.DeleteAsync(started.Id, stranger, CancellationToken.None));
        Assert.Empty(await service.ListAsync(stranger, all: true, CancellationToken.None));
        Assert.NotNull(await service.GetAsync(started.Id, new Caller("admin@example.com", IsAdmin: true), CancellationToken.None));
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task Events_of_another_owners_run_are_empty_for_a_stranger_and_a_live_snapshot_for_the_owner()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(owner: "owner@example.com"), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);
        await SettledAtExtractAsync(service, started.Id);

        // The run is held in the extract step, so it is live: the owner reads the live snapshot, which has no end yet.
        var owner = new Caller("owner@example.com", IsAdmin: false);
        var snapshot = await service.EventsAsync(started.Id, owner, CancellationToken.None);
        Assert.NotEmpty(snapshot);
        Assert.DoesNotContain(snapshot, e => e is RunFinished);
        Assert.Empty(await service.EventsAsync(started.Id, new Caller("someone@example.com", IsAdmin: false), CancellationToken.None));

        gate.TrySetResult();
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
        Assert.Contains(await service.EventsAsync(started.Id, Caller.Local, CancellationToken.None), e => e is RunFinished);
    }

    [Fact]
    public async Task One_owner_comparison_everywhere_so_get_and_list_agree_on_case()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(owner: "Alice"), CancellationToken.None);

        var lower = new Caller("alice", IsAdmin: false);
        Assert.NotNull(await service.GetAsync(started.Id, lower, CancellationToken.None));
        Assert.Single(await service.ListAsync(lower, all: false, CancellationToken.None));
        Assert.True(lower.CanSee("ALICE"));
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task Wait_returns_when_the_run_changes()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);
        await SettledAtExtractAsync(service, started.Id);

        // The run is blocked in the extract step, so nothing changes until the gate opens: the wait must still be waiting.
        var waiting = service.WaitAsync(started.Id, Caller.Local, Limit, CancellationToken.None);
        await Task.Yield();
        Assert.False(waiting.IsCompleted);
        gate.TrySetResult();

        var view = await waiting.WaitAsync(Limit);
        Assert.NotNull(view);
        Assert.True(view.Progress.Events > 0);
        Assert.True(view.Progress.Sources > 0);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task Cancel_marks_the_run_cancelled_and_removes_checkpoints()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);
        Assert.NotEmpty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));   // there is something to remove

        Assert.True(await service.CancelAsync(started.Id, Caller.Local, CancellationToken.None));
        var done = await UntilAsync(service, started.Id, r => r.Status is RunStatus.Cancelled or RunStatus.Failed or RunStatus.Interrupted);

        Assert.Equal(RunStatus.Cancelled, done.Status);
        Assert.Null(done.Error);
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
        Assert.Contains(await SavedEventsAsync(started.Id), e => e is RunFinished { Status: RunStatus.Cancelled });
        Assert.False(await service.CancelAsync(started.Id, Caller.Local, CancellationToken.None));
    }

    [Fact]
    public async Task One_at_a_time_queues_the_second_run()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(maxConcurrent: 1, extractGate: gate);
        await host.StartAsync(CancellationToken.None);

        var first = await service.StartAsync(Request(), CancellationToken.None);
        var second = await service.StartAsync(Request(question: "Where do gannets nest?"), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);

        Assert.Equal(RunStatus.Running, (await service.GetAsync(first.Id, Caller.Local, CancellationToken.None))!.Status);
        Assert.Equal(RunStatus.Queued, (await service.GetAsync(second.Id, Caller.Local, CancellationToken.None))!.Status);
        gate.TrySetResult();
        await UntilAsync(service, second.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task A_queued_run_can_be_cancelled_and_never_runs()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(maxConcurrent: 1, extractGate: gate);
        await host.StartAsync(CancellationToken.None);

        var first = await service.StartAsync(Request(), CancellationToken.None);
        var second = await service.StartAsync(Request(question: "Where do gannets nest?"), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);

        Assert.True(await service.CancelAsync(second.Id, Caller.Local, CancellationToken.None));
        Assert.Equal(RunStatus.Cancelled, (await service.GetAsync(second.Id, Caller.Local, CancellationToken.None))!.Status);
        Assert.Contains(await service.WatchAsync(second.Id, Caller.Local, CancellationToken.None).ToListAsync(), e => e is RunFinished { Status: RunStatus.Cancelled });

        gate.TrySetResult();
        await UntilAsync(service, first.Id, r => r.Status == RunStatus.Completed);

        // The worker passed over the cancelled run: it is still Cancelled and never started.
        var skipped = (await service.GetAsync(second.Id, Caller.Local, CancellationToken.None))!;
        Assert.Equal(RunStatus.Cancelled, skipped.Status);
        Assert.Null(skipped.StartedAt);
    }

    [Fact]
    public async Task Startup_resumes_interrupted_runs()
    {
        var gate = new TaskCompletionSource();
        var (firstService, firstHost, firstWorld) = Start(extractGate: gate);
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await firstWorld.World.ExtractStarted.Task.WaitAsync(Limit);

        await firstHost.StopAsync(CancellationToken.None);  // as on SIGTERM
        hosts.Remove(firstHost);
        var interrupted = (await firstService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!;
        Assert.Equal(RunStatus.Interrupted, interrupted.Status);
        Assert.NotNull(interrupted.Plan);
        Assert.NotEmpty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
        Assert.Contains(await SavedEventsAsync(started.Id), e => e is RunFinished { Status: RunStatus.Interrupted });

        var (secondService, secondHost, second) = Start();
        await secondHost.StartAsync(CancellationToken.None);
        var done = await UntilAsync(secondService, started.Id, r => r.Status == RunStatus.Completed);

        Assert.NotNull(done.ReportMarkdown);
        Assert.Empty(second.Search.Queries);   // resumed from a checkpoint, not started again
        Assert.Equal(ResearchMode.Fixed, done.Mode);
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_second_stop_keeps_the_plan_when_the_saved_log_never_read_it_back()
    {
        var (firstService, firstHost, first) = Start(extractGate: new TaskCompletionSource());
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await first.World.ExtractStarted.Task.WaitAsync(Limit);
        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);
        var plan = (await firstService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!.Plan;
        Assert.NotNull(plan);

        // The first stop came in the stream's lag: the plan is on the record, but its PlanReady never reached the log.
        var store = new RunStore(blobs, TimeProvider.System);
        var events = await store.GetEventsAsync(started.Id, CancellationToken.None);
        await store.SaveEventsAsync(started.Id, [.. events.Where(e => e is not PlanReady)], CancellationToken.None);

        // The run resumes past the plan step, so nothing makes the plan again. It blocks in extract and is stopped again.
        var (secondService, secondHost, second) = Start(extractGate: new TaskCompletionSource());
        await secondHost.StartAsync(CancellationToken.None);
        await second.World.ExtractStarted.Task.WaitAsync(Limit);
        await secondHost.StopAsync(CancellationToken.None);
        hosts.Remove(secondHost);

        var stopped = (await secondService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!;
        Assert.Equal(RunStatus.Interrupted, stopped.Status);
        Assert.NotNull(stopped.Plan);
        Assert.Equal(JsonSerializer.Serialize(plan), JsonSerializer.Serialize(stopped.Plan));
    }

    [Fact]
    public async Task Cancelling_a_resumed_run_stops_it_and_removes_checkpoints()
    {
        var firstGate = new TaskCompletionSource();
        var (firstService, firstHost, first) = Start(extractGate: firstGate);
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await first.World.ExtractStarted.Task.WaitAsync(Limit);
        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);

        // The second process resumes the run and blocks in the extract step again.
        var secondGate = new TaskCompletionSource();
        var (secondService, secondHost, second) = Start(extractGate: secondGate);
        await secondHost.StartAsync(CancellationToken.None);
        await second.World.ExtractStarted.Task.WaitAsync(Limit);

        Assert.True(await secondService.CancelAsync(started.Id, Caller.Local, CancellationToken.None));
        var done = await UntilAsync(secondService, started.Id, r => r.Status is RunStatus.Cancelled or RunStatus.Failed or RunStatus.Interrupted);

        Assert.Equal(RunStatus.Cancelled, done.Status);
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
    }

    [Fact]
    public async Task A_run_started_before_the_host_is_not_run_twice()
    {
        var (service, host, _) = Start();
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await host.StartAsync(CancellationToken.None);   // lists the Queued run and must not queue it again

        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
        await host.StopAsync(CancellationToken.None);

        Assert.Single(await SavedEventsAsync(started.Id), e => e is RunStarted);
    }

    [Fact]
    public async Task A_failed_run_keeps_its_reason_and_can_be_resumed()
    {
        var (service, host, h) = Start();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""");
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        var failed = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        Assert.StartsWith("The run stopped at plan:", failed.Error, StringComparison.Ordinal);
        h.Overrides.Remove("planner");
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task The_event_log_is_saved_during_the_run()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);
        await SettledAtExtractAsync(service, started.Id);
        await service.FlushLogAsync(started.Id);

        // The run is blocked in the extract step and has not finished, yet the earlier steps are already saved.
        Assert.Equal(RunStatus.Running, (await service.GetAsync(started.Id, Caller.Local, CancellationToken.None))!.Status);
        var saved = await SavedEventsAsync(started.Id);
        Assert.Contains(saved, e => e is PlanReady);
        Assert.Contains(saved, e => e is ModelUsage { Step: "plan" });
        Assert.Contains(saved, e => e is SourceScored);
        Assert.DoesNotContain(saved, e => e is ITransientEvent or RunFinished);

        var log = await TextAsync($"runs/{started.Id}/events.jsonl");
        Assert.DoesNotContain("section-delta", log, StringComparison.Ordinal);
        Assert.DoesNotContain("chat-entry-live", log, StringComparison.Ordinal);
        Assert.DoesNotContain(ScriptedResearch.PageSentinel, log, StringComparison.Ordinal);
        Assert.DoesNotContain("Text of https://", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Snippet for", log, StringComparison.Ordinal);
        gate.TrySetResult();
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task A_run_killed_without_the_interrupt_path_resumes_with_its_whole_history()
    {
        var gate = new TaskCompletionSource();
        var (firstService, firstHost, first) = Start(extractGate: gate);
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await first.World.ExtractStarted.Task.WaitAsync(Limit);
        await SettledAtExtractAsync(firstService, started.Id);
        await firstService.FlushLogAsync(started.Id);

        // The process dies here: nothing it tries to save from now on reaches storage.
        blobs.Frozen = true;
        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);
        blobs.Frozen = false;

        Assert.Equal(RunStatus.Running, (await firstService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!.Status);
        var before = await SavedEventsAsync(started.Id);
        Assert.Contains(before, e => e is ModelUsage { Step: "plan" });
        Assert.DoesNotContain(before, e => e is RunFinished);

        var (secondService, secondHost, second) = Start();
        await secondHost.StartAsync(CancellationToken.None);
        var done = await UntilAsync(secondService, started.Id, r => r.Status == RunStatus.Completed);

        Assert.Empty(second.Search.Queries);   // resumed from its checkpoint
        var after = await SavedEventsAsync(started.Id);
        Assert.Equal(2, after.Count(e => e is RunStarted));
        Assert.Equal(1, after.Count(e => e is ModelUsage { Step: "plan" }));   // the pre-crash plan call is kept, not repeated
        foreach (var e in before.OfType<ModelUsage>())
        {
            Assert.Contains(after, a => a == e);
        }

        var usage = after.OfType<ModelUsage>().ToList();
        Assert.Equal(usage.Sum(u => u.Calls), done.Usage.Calls);
        Assert.Equal(usage.Sum(u => u.InputTokens), done.Usage.InputTokens);
        Assert.Equal(usage.Sum(u => u.OutputTokens), done.Usage.OutputTokens);
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_resumed_run_that_was_still_queued_resumes_from_its_checkpoint_after_a_restart()
    {
        var (firstService, firstHost, first) = Start(maxConcurrent: 1);
        first.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await firstHost.StartAsync(CancellationToken.None);
        var failedRun = await firstService.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(firstService, failedRun.Id, r => r.Status == RunStatus.Failed);
        Assert.NotEmpty(await blobs.ListAsync($"checkpoints/{failedRun.Id}/", CancellationToken.None));

        // Keep the only worker busy, then resume the failed run: it waits in the queue.
        var gate = new TaskCompletionSource();
        first.ExtractGate = gate;
        first.Overrides.Remove("gap checker");
        var busy = await firstService.StartAsync(Request(question: "Where do gannets nest?"), CancellationToken.None);
        await UntilAsync(firstService, busy.Id, r => r.Status == RunStatus.Running);
        Assert.True(await firstService.ResumeAsync(failedRun.Id, Caller.Local, CancellationToken.None));
        Assert.Equal(RunStatus.Queued, (await firstService.GetAsync(failedRun.Id, Caller.Local, CancellationToken.None))!.Status);

        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);
        Assert.Equal(RunStatus.Queued, (await firstService.GetAsync(failedRun.Id, Caller.Local, CancellationToken.None))!.Status);

        var (secondService, secondHost, _) = Start(maxConcurrent: 2);
        await secondHost.StartAsync(CancellationToken.None);
        await UntilAsync(secondService, failedRun.Id, r => r.Status == RunStatus.Completed);

        var events = await SavedEventsAsync(failedRun.Id);
        Assert.Equal(1, events.Count(e => e is ModelUsage { Step: "plan" }));   // the plan step did not run again
        Assert.Contains(events, e => e is RunStarted { Resumed: true });
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_resumed_run_keeps_one_run_finished_event_the_new_one_at_the_end()
    {
        var (service, host, h) = Start();
        h.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);
        Assert.Single(await SavedEventsAsync(started.Id), e => e is RunFinished { Status: RunStatus.Failed });

        h.Overrides.Remove("gap checker");
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        var saved = await SavedEventsAsync(started.Id);
        Assert.Single(saved, e => e is RunFinished);
        Assert.IsType<RunFinished>(saved[^1]);
        Assert.Equal(RunStatus.Completed, ((RunFinished)saved[^1]).Status);
        Assert.Single(await service.WatchAsync(started.Id, Caller.Local, CancellationToken.None).ToListAsync(), e => e is RunFinished);
    }

    [Fact]
    public async Task A_resumed_run_keeps_the_mode_it_started_in_even_if_the_model_would_now_choose_another()
    {
        var gate = new TaskCompletionSource();
        var (firstService, firstHost, first) = Start(extractGate: gate);
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await first.World.ExtractStarted.Task.WaitAsync(Limit);
        await firstService.FlushLogAsync(started.Id);

        // The process dies mid-run: the record still reads Running, with no mode saved on it.
        blobs.Frozen = true;
        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);
        blobs.Frozen = false;
        Assert.Null((await firstService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!.Mode);

        // The next process has a model that would choose agent mode.
        var (secondService, secondHost, _) = Start(agentCapable: true);
        await secondHost.StartAsync(CancellationToken.None);
        var done = await UntilAsync(secondService, started.Id, r => r.Status == RunStatus.Completed);

        Assert.Equal(ResearchMode.Fixed, done.Mode);
        Assert.All((await SavedEventsAsync(started.Id)).OfType<RunStarted>(), e => Assert.Equal(ResearchMode.Fixed, e.Mode));
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_resumed_run_waiting_in_the_queue_gives_its_earlier_events_to_a_watcher()
    {
        var (service, host, first) = Start(maxConcurrent: 1);
        first.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await host.StartAsync(CancellationToken.None);
        var failedRun = await service.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(service, failedRun.Id, r => r.Status == RunStatus.Failed);

        var gate = new TaskCompletionSource();
        first.ExtractGate = gate;
        first.Overrides.Remove("gap checker");
        var busy = await service.StartAsync(Request(question: "Where do gannets nest?"), CancellationToken.None);
        await UntilAsync(service, busy.Id, r => r.Status == RunStatus.Running);
        Assert.True(await service.ResumeAsync(failedRun.Id, Caller.Local, CancellationToken.None));

        // The run is still queued. A watcher that joins now gets the events saved before, and not the old RunFinished.
        var seen = new List<RunEvent>();
        var gotPlan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watched = Task.Run(async () =>
        {
            await foreach (var e in service.WatchAsync(failedRun.Id, Caller.Local, CancellationToken.None))
            {
                lock (seen)
                {
                    seen.Add(e);
                }

                if (e is PlanReady)
                {
                    gotPlan.TrySetResult();
                }
            }
        });
        await gotPlan.Task.WaitAsync(Limit);
        Assert.Equal(RunStatus.Queued, (await service.GetAsync(failedRun.Id, Caller.Local, CancellationToken.None))!.Status);
        lock (seen)
        {
            Assert.DoesNotContain(seen, e => e is RunFinished);
        }

        gate.TrySetResult();
        await watched.WaitAsync(Limit);
        Assert.Single(seen, e => e is RunFinished);
        Assert.IsType<RunFinished>(seen[^1]);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"x\":1}")]
    public async Task A_run_whose_checkpoint_cannot_be_restored_starts_again_once_and_says_so(string corruption)
    {
        var (service, host, h) = Start();
        h.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        var checkpointKeys = (await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None)).Where(k => !k.EndsWith("index.json", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(checkpointKeys);
        foreach (var key in checkpointKeys)
        {
            await blobs.PutAsync(key, Encoding.UTF8.GetBytes(corruption), CancellationToken.None);
        }

        h.Overrides.Remove("gap checker");
        var searchesBefore = h.Search.Queries.Count;
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        var done = await UntilAsync(service, started.Id, r => r.Status is RunStatus.Completed or RunStatus.Failed);

        Assert.True(done.Status == RunStatus.Completed, done.Error);
        Assert.True(h.Search.Queries.Count > searchesBefore);   // it started again from the question
        var saved = await SavedEventsAsync(started.Id);
        Assert.Single(saved, e => e is ChatEntry { Kind: ChatEntryKind.Note, Text: "The saved progress could not be restored, so the run started again." });
        Assert.Single(saved, e => e is RunFinished);
        Assert.NotEmpty(blobs.ProgressWrites);
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
    }

    public static TheoryData<string> StorageFaults => ["io", "service", "timeout"];

    [Theory]
    [MemberData(nameof(StorageFaults))]
    public async Task A_storage_fault_reading_a_checkpoint_fails_the_run_and_keeps_its_checkpoints(string fault)
    {
        var (service, host, h) = Start();
        h.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);
        var before = await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None);
        Assert.NotEmpty(before);

        h.Overrides.Remove("gap checker");
        blobs.CheckpointReadFault = () => fault switch
        {
            "io" => new IOException("The disk failed."),
            "service" => new ServiceFailedException("store", "The store did not answer."),
            _ => new TimeoutException(),
        };
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        var failed = await UntilAsync(service, started.Id, r => r.Status is RunStatus.Completed or RunStatus.Failed && r.FinishedAt is not null);

        Assert.Equal(RunStatus.Failed, failed.Status);
        Assert.Equal(before.Order().ToList(), (await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None)).Order().ToList());
        Assert.DoesNotContain(await SavedEventsAsync(started.Id), e => e is ChatEntry { Kind: ChatEntryKind.Note, Chat: "restart" });

        // The fault clears and Resume tries again from the same checkpoint.
        blobs.CheckpointReadFault = null;
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task A_checkpoint_from_a_graph_with_other_executors_starts_again_once_and_says_so()
    {
        var (service, host, h) = Start();
        h.Overrides["gap checker"] = _ => ScriptedChatClient.Text("not json");
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(rounds: 1), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        // Rename every executor in the saved checkpoints, as if the graph had been changed since.
        foreach (var key in (await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None)).Where(k => !k.EndsWith("index.json", StringComparison.Ordinal)))
        {
            var text = await TextAsync(key);
            foreach (var id in new[] { "assemble", "extract", "fixed-search", "gap-check", "plan", "score", "search-agent", "write" })
            {
                text = text.Replace($"\"{id}\"", $"\"old-{id}\"", StringComparison.Ordinal);
            }

            await blobs.PutAsync(key, Encoding.UTF8.GetBytes(text), CancellationToken.None);
        }

        h.Overrides.Remove("gap checker");
        Assert.True(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        var done = await UntilAsync(service, started.Id, r => r.Status is RunStatus.Completed or RunStatus.Failed);

        Assert.True(done.Status == RunStatus.Completed, done.Error);
        Assert.Single(await SavedEventsAsync(started.Id), e => e is ChatEntry { Kind: ChatEntryKind.Note, Text: "The saved progress could not be restored, so the run started again." });
    }

    [Fact]
    public async Task A_failed_runs_usage_is_the_sum_of_its_model_usage_events()
    {
        var (service, host, h) = Start();
        h.Overrides["writer"] = _ => ScriptedChatClient.Text("Too short [S1].");
        await host.StartAsync(CancellationToken.None);

        var started = await service.StartAsync(Request(), CancellationToken.None);
        var failed = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        var usage = (await SavedEventsAsync(started.Id)).OfType<ModelUsage>().ToList();
        Assert.NotEmpty(usage);
        Assert.Equal(usage.Sum(u => u.Calls), failed.Usage.Calls);
        Assert.Equal(usage.Sum(u => u.InputTokens), failed.Usage.InputTokens);
        Assert.Equal(usage.Sum(u => u.OutputTokens), failed.Usage.OutputTokens);
        Assert.NotNull(failed.Plan);
    }

    [Fact]
    public async Task A_completed_runs_usage_is_the_sum_of_its_model_usage_events()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        var done = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        var usage = (await SavedEventsAsync(started.Id)).OfType<ModelUsage>().ToList();
        Assert.Equal(usage.Sum(u => u.Calls), done.Usage.Calls);
        Assert.Equal(usage.Sum(u => u.InputTokens), done.Usage.InputTokens);
        Assert.Equal(usage.Sum(u => u.OutputTokens), done.Usage.OutputTokens);
    }

    [Fact]
    public async Task Transient_events_reach_live_watchers_but_are_never_saved()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);

        // The watcher joins while the run is blocked before writing, so every section delta is still to come. Its first
        // event proves it has joined: the history it gets and its place among the watchers are fixed under one lock.
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watched = Task.Run(async () =>
        {
            var seen = new List<RunEvent>();
            await foreach (var e in service.WatchAsync(started.Id, Caller.Local, CancellationToken.None))
            {
                seen.Add(e);
                joined.TrySetResult();
            }

            return seen;
        });
        await joined.Task.WaitAsync(Limit);
        gate.TrySetResult();
        var live = await watched.WaitAsync(Limit);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        Assert.Contains(live, e => e is SectionDelta);
        Assert.DoesNotContain(await SavedEventsAsync(started.Id), e => e is ITransientEvent);
        var log = await TextAsync($"runs/{started.Id}/events.jsonl");
        Assert.DoesNotContain("section-delta", log, StringComparison.Ordinal);
        Assert.DoesNotContain("chat-entry-live", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saved_event_log_holds_no_page_text_or_snippets()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        var log = await TextAsync($"runs/{started.Id}/events.jsonl");
        Assert.Contains("chat-entry", log, StringComparison.Ordinal);
        Assert.DoesNotContain("chat-entry-live", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Text of https://", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Snippet for", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_page_text_reaches_the_run_record_the_event_log_or_any_checkpoint()
    {
        // A run that fails after writing keeps its checkpoints, so all three kinds of saved file can be read.
        var (service, host, h) = Start(rounds: 1);
        h.Overrides["writer"] = _ => ScriptedChatClient.Text("Too short [S1].");
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        var keys = (await blobs.ListAsync($"runs/{started.Id}/", CancellationToken.None))
            .Concat(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None))
            .ToList();
        Assert.Contains($"runs/{started.Id}/run.json", keys);
        Assert.Contains($"runs/{started.Id}/events.jsonl", keys);
        Assert.Contains(keys, k => k.StartsWith("checkpoints/", StringComparison.Ordinal) && k != $"checkpoints/{started.Id}/index.json");
        foreach (var key in keys)
        {
            var text = await TextAsync(key);
            Assert.DoesNotContain(ScriptedResearch.PageSentinel, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Text of https://", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Snippet for", text, StringComparison.Ordinal);
        }

        var saved = await SavedEventsAsync(started.Id);
        Assert.Contains(saved, e => e is ChatEntry { Kind: ChatEntryKind.Reply });
    }

    [Fact]
    public async Task An_unexpected_exceptions_message_is_never_saved()
    {
        var (service, host, h) = Start();
        const string secret = "SECRET-SERVER-TEXT-91c2";
        h.Overrides["planner"] = _ => throw new InvalidOperationException(secret);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        var failed = await UntilAsync(service, started.Id, r => r.Status == RunStatus.Failed);

        Assert.NotNull(failed.Error);
        Assert.DoesNotContain(secret, failed.Error, StringComparison.Ordinal);
        foreach (var key in await blobs.ListAsync($"runs/{started.Id}/", CancellationToken.None))
        {
            Assert.DoesNotContain(secret, await TextAsync(key), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Deleting_a_running_run_stops_it_and_leaves_nothing_behind()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);

        Assert.True(await service.DeleteAsync(started.Id, Caller.Local, CancellationToken.None));

        Assert.Null(await service.GetAsync(started.Id, Caller.Local, CancellationToken.None));
        Assert.Empty(await blobs.ListAsync($"runs/{started.Id}/", CancellationToken.None));
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
        Assert.Empty(await service.ListAsync(Caller.Local, all: true, CancellationToken.None));
        Assert.False(service.HasActiveRuns);
    }

    [Fact]
    public async Task Only_a_failed_or_interrupted_run_can_be_resumed()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await UntilAsync(service, started.Id, r => r.Status == RunStatus.Completed);

        Assert.False(await service.ResumeAsync(started.Id, Caller.Local, CancellationToken.None));
        Assert.False(await service.ResumeAsync("r_doesnotexist", Caller.Local, CancellationToken.None));
    }

    [Fact]
    public async Task The_service_registration_shares_one_runner_and_one_service()
    {
        var (_, _, h) = Start();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IBlobStore>(blobs);
        services.AddSingleton<IRunStore>(sp => new RunStore(sp.GetRequiredService<IBlobStore>(), TimeProvider.System));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new CredibilityScorer(CredibilityRules.LoadDefault()));
        services.AddSingleton<Gannet.Core.Services.IServiceCatalog>(new FakeServiceCatalog(h.Search, h.Reader));
        services.AddSingleton<IChatClientFactory>(new FakeChatClientFactory(h.Model, new ModelCapabilities(8192, false)));
        services.Configure<GannetOptions>(_ => { });
        services.AddGannetResearch(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<ResearchRunner>(), provider.GetRequiredService<ResearchRunner>());
        Assert.Same(provider.GetRequiredService<RunService>(), provider.GetRequiredService<IRunService>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is RunHost);
        Assert.NotNull(provider.GetRequiredService<RequestBuilder>());
    }

    [Fact]
    public async Task A_host_that_does_not_resume_leaves_interrupted_runs_alone()
    {
        var gate = new TaskCompletionSource();
        var (firstService, firstHost, first) = Start(extractGate: gate);
        await firstHost.StartAsync(CancellationToken.None);
        var started = await firstService.StartAsync(Request(), CancellationToken.None);
        await first.World.ExtractStarted.Task.WaitAsync(Limit);
        await firstHost.StopAsync(CancellationToken.None);
        hosts.Remove(firstHost);

        var (secondService, secondHost, _) = Start(resumeOnStart: false);
        await secondHost.StartAsync(CancellationToken.None);

        // Workers start only after the resume step, so a new run finishing proves the step has passed.
        var fresh = await secondService.StartAsync(Request(question: "A different question?"), CancellationToken.None);
        await UntilAsync(secondService, fresh.Id, r => r.Status == RunStatus.Completed);

        Assert.Equal(RunStatus.Interrupted, (await secondService.GetAsync(started.Id, Caller.Local, CancellationToken.None))!.Status);
        gate.TrySetResult();
    }
}
