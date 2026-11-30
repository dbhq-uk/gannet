using System.Text;
using Gannet.Core.Configuration;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Storage;
using Gannet.Research.Prompts;
using Gannet.Research.Runs;
using Gannet.Research.Tests.Workflow;
using Gannet.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Tests.Runs;

public sealed class RunServiceTests : IAsyncDisposable
{
    // A failure test waits for a state, not for a time. The limit only ends a hung test, so it is generous.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly InMemoryBlobStore blobs = new();
    private readonly List<RunHost> hosts = [];
    private readonly List<Harness> harnesses = [];

    private (RunService Service, RunHost Host, Harness Harness) Start(int maxConcurrent = 2, int rounds = 0, TaskCompletionSource? extractGate = null)
    {
        var h = new Harness(ResearchMode.Fixed, rounds) { ExtractGate = extractGate };
        harnesses.Add(h);
        var options = Options.Create(new GannetOptions
        {
            Runs = new RunsOptions { MaxConcurrent = maxConcurrent },
            Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = rounds, MaxSections = 4 },
        });
        var store = new RunStore(blobs, TimeProvider.System);
        var factory = new FakeChatClientFactory(h.Model, new ModelCapabilities(8192, false)); // fixed mode
        var catalog = new FakeServiceCatalog(h.Search, h.Reader);
        var runner = new ResearchRunner(factory, catalog, new CredibilityScorer(CredibilityRules.LoadDefault()), new PromptLibrary(null), blobs, options, TimeProvider.System);
        var service = new RunService(store, runner, blobs, TimeProvider.System, NullLogger<RunService>.Instance);
        var host = new RunHost(service, store, options, NullLogger<RunHost>.Instance);
        hosts.Add(host);
        return (service, host, h);
    }

    private static ResearchRequest Request(string owner = "dan@dbhq.uk", string question = "How do gannets dive?") =>
        new() { Question = question, Owner = owner, MainModel = "scripted", Search = "fake", Readers = ["builtin"], Budget = new ResearchBudget { MaxSearches = 3, ResultsPerSearch = 2, MaxPages = 6, MaxRounds = 0, MaxSections = 4 } };

    private static async Task<RunRecord> UntilAsync(RunService service, string id, Func<RunRecord, bool> done)
    {
        using var limit = new CancellationTokenSource(Limit);
        while (true)
        {
            var run = await service.GetAsync(id, Caller.Local, CancellationToken.None);
            if (run is not null && done(run))
            {
                return run;
            }

            try
            {
                await Task.Delay(20, limit.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Run {id} did not reach the expected state (last status {run?.Status}).");
            }
        }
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
        Assert.Empty(await blobs.ListAsync($"checkpoints/{started.Id}/", CancellationToken.None));
    }

    [Fact]
    public async Task Another_owner_sees_nothing_and_an_admin_sees_everything()
    {
        var (service, host, _) = Start();
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(owner: "dan@dbhq.uk"), CancellationToken.None);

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
    public async Task Wait_returns_when_the_run_changes()
    {
        var gate = new TaskCompletionSource();
        var (service, host, h) = Start(extractGate: gate);
        await host.StartAsync(CancellationToken.None);
        var started = await service.StartAsync(Request(), CancellationToken.None);
        await h.World.ExtractStarted.Task.WaitAsync(Limit);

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
}
