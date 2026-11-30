using Gannet.Core.Configuration;
using Gannet.Core.Domain;
using Gannet.Core.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Runs;

/// <summary>Works the run queue with a fixed number of workers, and picks up runs a previous process left unfinished.</summary>
public sealed partial class RunHost(RunService service, IRunStore store, IOptions<GannetOptions> options, ILogger<RunHost> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (options.Value.Runs.ResumeOnStart)
            {
                foreach (var run in await store.ListAsync(null, stoppingToken))
                {
                    if (run.Status is RunStatus.Queued or RunStatus.Running or RunStatus.Interrupted)
                    {
                        LogRequeue(log, run.Id, run.Status);
                        await service.EnqueueAsync(run.Id, resume: true, stoppingToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        var workers = Enumerable.Range(0, Math.Max(1, options.Value.Runs.MaxConcurrent)).Select(_ => WorkAsync(stoppingToken));
        await Task.WhenAll(workers);
    }

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (id, resume) in service.Queue.ReadAllAsync(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    // Shutting down: leave the run Queued for the next process, rather than start it just to interrupt it.
                    break;
                }

                try
                {
                    await service.ExecuteAsync(id, resume, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // A storage fault on one run must not stop the worker, or the queue would stall behind it.
                    LogWorkerFault(log, id, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Picking up run {RunId} left {Status} by a previous process")]
    private static partial void LogRequeue(ILogger logger, string runId, RunStatus status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId} could not be worked")]
    private static partial void LogWorkerFault(ILogger logger, string runId, Exception exception);
}
