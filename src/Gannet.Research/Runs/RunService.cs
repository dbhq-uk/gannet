using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Gannet.Core.Storage;
using Gannet.Research.Workflow;
using Microsoft.Extensions.Logging;

namespace Gannet.Research.Runs;

public sealed partial class RunService(IRunStore store, ResearchRunner runner, IBlobStore blobs, TimeProvider time, ILogger<RunService> log) : IRunService
{
    private readonly Channel<(string Id, bool Resume)> queue = Channel.CreateUnbounded<(string, bool)>();
    private readonly ConcurrentDictionary<string, LiveRun> live = new(StringComparer.Ordinal);

    /// <summary>How often a running run's event log is rewritten, besides at each new step.</summary>
    internal static readonly TimeSpan LogSaveInterval = TimeSpan.FromSeconds(5);

    internal ChannelReader<(string Id, bool Resume)> Queue => queue.Reader;

    /// <summary>Completes when every mid-run log save asked for so far is written. For tests.</summary>
    internal Task FlushLogAsync(string id) => live.TryGetValue(id, out var running) && running.Saver is { } saver ? saver.FlushAsync() : Task.CompletedTask;

    public bool HasActiveRuns => !live.IsEmpty;

    public async Task<RunRecord> StartAsync(ResearchRequest request, CancellationToken ct)
    {
        var record = new RunRecord
        {
            Id = RunIds.New(),
            Owner = request.Owner,
            Question = request.Question,
            Request = request,
            Status = RunStatus.Queued,
            CreatedAt = time.GetUtcNow(),
        };
        await store.SaveAsync(record, ct);
        await EnqueueAsync(record.Id, resume: false, ct);
        return record;
    }

    /// <summary>Queues a run. A run already queued or running in this process is left alone, so no run is worked twice.</summary>
    internal async Task EnqueueAsync(string id, bool resume, CancellationToken ct)
    {
        var running = new LiveRun(id);
        if (resume)
        {
            // Seed before the run is visible, so a watcher that attaches while it waits in the queue gets its history.
            running.Seed(await store.GetEventsAsync(id, CancellationToken.None), (await store.GetAsync(id, CancellationToken.None))?.Plan);
        }

        if (!live.TryAdd(id, running))
        {
            return;
        }

        await queue.Writer.WriteAsync((id, resume), ct);
    }

    public async Task<RunRecord?> GetAsync(string id, Caller caller, CancellationToken ct)
    {
        var record = await store.GetAsync(id, ct);
        return record is not null && caller.CanSee(record.Owner) ? record : null;
    }

    public async Task<IReadOnlyList<RunSummary>> ListAsync(Caller caller, bool all, CancellationToken ct) =>
        await store.ListAsync(caller.IsAdmin && all ? null : caller.Owner, ct);

    public async IAsyncEnumerable<RunEvent> WatchAsync(string id, Caller caller, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            yield break;
        }

        if (live.TryGetValue(id, out var running))
        {
            await foreach (var e in running.WatchAsync(ct))
            {
                yield return e;
            }

            yield break;
        }

        foreach (var e in await store.GetEventsAsync(id, ct))
        {
            yield return e;
        }
    }

    public async Task<IReadOnlyList<RunEvent>> EventsAsync(string id, Caller caller, CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            return [];
        }

        return live.TryGetValue(id, out var running) ? running.Snapshot() : await store.GetEventsAsync(id, ct);
    }

    public async Task<RunView?> WaitAsync(string id, Caller caller, TimeSpan wait, CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            return null;
        }

        if (live.TryGetValue(id, out var running))
        {
            await running.WaitForChangeAsync(wait, ct);
        }

        var record = await store.GetAsync(id, ct);
        var events = live.TryGetValue(id, out running) ? running.Snapshot() : await store.GetEventsAsync(id, ct);
        return record is null ? null : new RunView(record, RunProgress.From(events));
    }

    public async Task<bool> CancelAsync(string id, Caller caller, CancellationToken ct)
    {
        var record = await GetAsync(id, caller, ct);
        if (record is null || record.Status is RunStatus.Completed or RunStatus.Cancelled or RunStatus.Failed)
        {
            return false;
        }

        live.TryGetValue(id, out var running);
        if (running is not null && await running.RequestCancelAsync())
        {
            // A worker has the run and its token is cancelled; the worker saves the run as Cancelled.
            return true;
        }

        // Not started (queued, or left unfinished by an earlier process): nothing is running, so finish it here.
        var finished = new RunFinished(RunStatus.Cancelled, null) { At = time.GetUtcNow() };
        try
        {
            IReadOnlyList<RunEvent> events = [.. running?.Snapshot() ?? await store.GetEventsAsync(id, ct), finished];
            await store.SaveEventsAsync(id, events, CancellationToken.None);
            await DeleteCheckpointsAsync(id);
            await store.SaveAsync(record with { Status = RunStatus.Cancelled, FinishedAt = time.GetUtcNow(), Usage = UsageOf(events) }, CancellationToken.None);

            // The record says Cancelled before the watchers are told.
            running?.Publish(finished);
        }
        finally
        {
            if (running is not null)
            {
                // However the saves went, nobody may be left watching. Remove first: Finish releases anyone waiting on the run, and they must find no stale entry.
                live.TryRemove(new KeyValuePair<string, LiveRun>(id, running));
                running.Finish();
            }
        }

        return true;
    }

    public async Task<bool> ResumeAsync(string id, Caller caller, CancellationToken ct)
    {
        var record = await GetAsync(id, caller, ct);
        if (record is null || record.Status is not (RunStatus.Failed or RunStatus.Interrupted))
        {
            return false;
        }

        // The record reads Failed or Interrupted a moment before the run's worker lets go of it. Wait for that, so a
        // resume straight after the status changes is not refused.
        if (live.TryGetValue(id, out var finishing))
        {
            await finishing.Completion.WaitAsync(ct);
        }

        await store.SaveAsync(record with { Status = RunStatus.Queued, Error = null, FinishedAt = null }, ct);
        await EnqueueAsync(id, resume: true, ct);
        return true;
    }

    public async Task<bool> DeleteAsync(string id, Caller caller, CancellationToken ct)
    {
        if (await GetAsync(id, caller, ct) is null)
        {
            return false;
        }

        live.TryGetValue(id, out var running);
        await CancelAsync(id, caller, ct);

        // A run still stopping would save itself again after the delete, so wait for it to finish first.
        if (running is not null)
        {
            await running.Completion.WaitAsync(ct);
        }

        await store.DeleteAsync(id, ct);
        return true;
    }

    public Task<RunSummary?> FindPreviousAsync(Caller caller, string question, CancellationToken ct) =>
        store.FindPreviousAsync(caller.Owner, question, ct);

    /// <summary>Runs one queued run to the end. Called by <see cref="RunHost"/>'s workers.</summary>
    internal async Task ExecuteAsync(string id, bool resume, CancellationToken hostStopping)
    {
        var record = await store.GetAsync(id, CancellationToken.None);
        if (record is null || record.Status is RunStatus.Completed or RunStatus.Cancelled)
        {
            if (live.TryRemove(id, out var stale))
            {
                stale.Finish();
            }

            return;
        }

        var running = live.GetOrAdd(id, _ => new LiveRun(id));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(hostStopping);
        if (running.Begin(cts) != BeginResult.Started)
        {
            // Cancelled while queued (Cancel finished it), or already with another worker.
            return;
        }

        try
        {
            running.Saver = new EventLogSaver(store, running, time, LogSaveInterval, e => LogEventSaveFailed(log, id, e));
            // A resumed run keeps the mode it started in: the graph routes by the checkpointed state, not by the model today.
            record = record with { Mode = record.Mode ?? running.Mode, Status = RunStatus.Running, StartedAt = record.StartedAt ?? time.GetUtcNow(), FinishedAt = null, Error = null };
            await store.SaveAsync(record, CancellationToken.None);
            await RunToEndAsync(record, resume, running, cts, hostStopping);
        }
        finally
        {
            // However the run ended, nobody may be left watching it, and the next Resume must find no stale entry.
            live.TryRemove(new KeyValuePair<string, LiveRun>(id, running));
            running.Finish();
        }
    }

    private async Task RunToEndAsync(RunRecord record, bool resume, LiveRun running, CancellationTokenSource cts, CancellationToken hostStopping)
    {
        try
        {
            var outcome = await runner.RunAsync(record, resume, e => { running.Publish(e); running.Saver?.OnEvent(e); }, cts.Token, running.NotePlan);
            var final = outcome.Final;
            var finished = new RunFinished(RunStatus.Completed, null) { At = time.GetUtcNow() };
            await SaveFinishedAsync(running, finished, record with
            {
                Status = RunStatus.Completed,
                FinishedAt = time.GetUtcNow(),
                Mode = outcome.Mode,
                Plan = final.Plan,
                Sources = final.Sources,
                ReportMarkdown = final.Report?.Markdown,
                References = final.Report?.References ?? [],
                CitationCoverage = final.Report?.CitationCoverage,
                CitationOffsets = final.Report?.CitationOffsets,
            }, deleteCheckpoints: true);
        }
        catch (Exception) when (cts.IsCancellationRequested && running.CancelRequested)
        {
            // The person cancelled. A cancelled step arrives as a failure event, so decide by the token, not the exception.
            var finished = new RunFinished(RunStatus.Cancelled, null) { At = time.GetUtcNow() };
            await SaveFinishedAsync(running, finished, record with { Status = RunStatus.Cancelled, FinishedAt = time.GetUtcNow(), Mode = running.Mode ?? record.Mode, Plan = running.LastPlan }, deleteCheckpoints: true);
        }
        catch (Exception) when (cts.IsCancellationRequested && hostStopping.IsCancellationRequested)
        {
            const string reason = "gannet stopped while this run was in progress; it resumes from its last checkpoint when gannet starts again.";
            var finished = new RunFinished(RunStatus.Interrupted, reason) { At = time.GetUtcNow() };
            await SaveFinishedAsync(running, finished, record with { Status = RunStatus.Interrupted, Mode = running.Mode ?? record.Mode, Plan = running.LastPlan, Error = reason }, deleteCheckpoints: false);
        }
        catch (Exception e)
        {
            var reason = Describe(e);
            if (!e.Data.Contains(FinalSaveMark))
            {
                // A fault on the last save was already logged as such; it is not a research failure.
                LogRunFailed(log, record.Id, e);
            }

            var finished = new RunFinished(RunStatus.Failed, reason) { At = time.GetUtcNow() };
            await SaveFinishedAsync(running, finished, record with { Status = RunStatus.Failed, FinishedAt = time.GetUtcNow(), Mode = running.Mode ?? record.Mode, Plan = running.LastPlan, Error = reason }, deleteCheckpoints: false);
        }
    }

    private const string FinalSaveMark = "gannet.final-save";

    /// <summary>
    /// Saves the log, then the checkpoint clean-up, then the record, then tells the watchers. The record goes before the
    /// event: a watcher that reads the record the moment it sees RunFinished (the CLI does) must find it finished.
    /// The log is saved with the event in it, so a run found by its saved log reads the same.
    /// </summary>
    private async Task SaveFinishedAsync(LiveRun running, RunFinished finished, RunRecord record, bool deleteCheckpoints)
    {
        // The last mid-run save must land before the final one, or it could overwrite it.
        if (running.Saver is { } saver)
        {
            await saver.CloseAsync();
        }

        try
        {
            IReadOnlyList<RunEvent> events = [.. running.Snapshot(), finished];
            await store.SaveEventsAsync(record.Id, events, CancellationToken.None);
            if (deleteCheckpoints)
            {
                await DeleteCheckpointsAsync(record.Id);
            }

            // The run's usage is the sum of its model-usage events, which the log holds once for every call (Task 24 ruling).
            await store.SaveAsync(record with { Usage = UsageOf(events) }, CancellationToken.None);
        }
        catch (Exception e)
        {
            // Every call above uses CancellationToken.None, so an OperationCanceledException here is the store's own (an HTTP timeout).
            // Logged apart from "run failed", so a storage fault on the last save is not mistaken for a research failure.
            LogFinalSaveFailed(log, record.Id, e);
            e.Data[FinalSaveMark] = true;
            throw;
        }

        running.Publish(finished);
    }

    private async Task DeleteCheckpointsAsync(string id)
    {
        foreach (var key in await blobs.ListAsync($"checkpoints/{id}/", CancellationToken.None))
        {
            await blobs.DeleteAsync(key, CancellationToken.None);
        }
    }

    private static UsageTotals UsageOf(IEnumerable<RunEvent> events)
    {
        var total = UsageTotals.Zero;
        foreach (var usage in events.OfType<ModelUsage>())
        {
            total = total.Add(new UsageTotals(usage.Calls, usage.InputTokens, usage.OutputTokens));
        }

        return total;
    }

    private static string Describe(Exception raised)
    {
        var e = Unwrap(raised);
        return e switch
        {
            ResearchGuardException guard => $"The run stopped at {guard.Step}: {guard.Message}",
            ModelOutputException model => model.Message,
            ServiceException service => service.Message,
            UnknownServiceException unknown => unknown.Message,
            // Never e.Message: an unexpected exception can carry server or page text, and this string is saved (Phase 3 review).
            _ => $"The run failed ({e.GetType().Name}).",
        };
    }

    /// <summary>The workflow may wrap a step's exception; find the one gannet wrote, if any.</summary>
    private static Exception Unwrap(Exception e)
    {
        for (var current = e; current is not null; current = current is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : current.InnerException)
        {
            if (current is ResearchGuardException or ModelOutputException or ServiceException or UnknownServiceException)
            {
                return current;
            }

            if (current is not (AggregateException or TargetInvocationException) && current.InnerException is null)
            {
                break;
            }
        }

        return e;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving the event log of run {RunId} failed; the next save will try again")]
    private static partial void LogEventSaveFailed(ILogger logger, string runId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The final save of run {RunId} failed")]
    private static partial void LogFinalSaveFailed(ILogger logger, string runId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} failed")]
    private static partial void LogRunFailed(ILogger logger, string runId, Exception exception);
}
