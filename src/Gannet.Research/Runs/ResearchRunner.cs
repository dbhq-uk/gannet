using System.Text.Json;
using Gannet.Core.Citations;
using Gannet.Core.Configuration;
using Gannet.Core.Credibility;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Core.Storage;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Runs;

public sealed record RunOutcome(ResearchState Final, ResearchMode Mode);

/// <summary>Runs one research workflow from the start or from its latest checkpoint.</summary>
public sealed class ResearchRunner(
    IChatClientFactory models,
    IServiceCatalog catalog,
    CredibilityScorer credibility,
    PromptLibrary prompts,
    IBlobStore blobs,
    IOptions<GannetOptions> options,
    TimeProvider time,
    ILogger<ResearchRunner>? log = null)
{
    // One checkpoint store for the process, shared by every run: it serialises its index writes with a lock per instance,
    // so a store per run could lose index entries (Task 31 review).
    private readonly CheckpointManager checkpoints = BlobCheckpointStore.CreateManager(blobs);

    internal CheckpointManager Checkpoints => checkpoints;

    public async Task<RunOutcome> RunAsync(RunRecord record, bool resume, Action<RunEvent> publish, CancellationToken ct, Action<ResearchPlan>? planKnown = null)
    {
        var request = record.Request;
        var main = await models.GetAsync(request.MainModel, ct);
        var fast = request.FastModel is null ? main : await models.GetAsync(request.FastModel, ct);
        var mode = record.Mode ?? (main.Capabilities.CanRunAgentMode ? ResearchMode.Agent : ResearchMode.Fixed);

        var context = new RunContext
        {
            RunId = record.Id,
            Request = request,
            Main = main,
            Fast = fast,
            Search = catalog.GetSearch(request.Search),
            Readers = new ReaderChain([.. request.Readers.Select(catalog.GetReader)]),
            Credibility = credibility,
            Prompts = prompts,
            CitationStyle = CitationStyles.Get(request.CitationStyle),
            Time = time,
            MaxPageCharacters = options.Value.Readers.MaxCharacters,
            Concurrency = Math.Clamp(options.Value.Runs.ModelConcurrency, 1, 32),

            // Agent Framework does not pass the caller's token into an executor, so every executor links this one instead.
            // It is the run's own token: Cancel and host shutdown both trigger it, on fresh and resumed runs alike.
            RunCancellation = ct,
            PlanKnown = planKnown,
            Progress = new StepProgress(blobs, record.Id, log),
        };

        var checkpoint = resume ? await checkpoints.GetLatestCheckpointAsync(record.Id, ct) : null;

        publish(new RunStarted(mode, main.Name, fast.Name, request.Search, request.Readers, checkpoint is not null) { At = time.GetUtcNow() });

        var initial = new ResearchState { RunId = record.Id, Question = request.Question, Mode = mode };
        await using var run = await OpenAsync(context, checkpoint, initial, publish, ct);

        // Cancelling the watch alone does not stop the workflow; stop it explicitly.
        await using var stop = ct.Register(() => _ = run.CancelRunAsync().AsTask());

        await foreach (var evt in run.WatchStreamAsync(ct))
        {
            switch (evt)
            {
                case GannetWorkflowEvent g:
                    publish(g.RunEvent);
                    break;
                case WorkflowOutputEvent { Data: ResearchState final }:
                    return new RunOutcome(final, final.Mode);
                case ExecutorFailedEvent failed:
                    throw failed.Data as Exception ?? new InvalidOperationException($"The {failed.ExecutorId} step failed.");
                case WorkflowErrorEvent error:
                    throw error.Exception ?? new InvalidOperationException("The research workflow failed.");
            }
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException("The research workflow ended without a report.");
    }

    /// <summary>
    /// True when a failure of the restore call means the saved content is bad, as against storage that failed to deliver
    /// it. Checked against the Agent Framework 1.25.0 source and by test: unreadable or garbled JSON (JsonException,
    /// NotSupportedException, and ArgumentNullException when valid JSON lacks the members the checkpoint needs), data
    /// the framework cannot turn into a checkpoint (InvalidOperationException from its marshaller), a missing blob
    /// (KeyNotFoundException from the blob store) and a checkpoint that does not fit the graph (InvalidDataException,
    /// "not compatible with the workflow"). Anything else, such as IOException, ServiceException, TimeoutException,
    /// HttpRequestException or cancellation, may pass on the next try, so it fails the run and keeps the checkpoints.
    /// </summary>
    private static bool IsBadCheckpoint(Exception e) =>
        e is JsonException or NotSupportedException or ArgumentNullException or InvalidOperationException or InvalidDataException or KeyNotFoundException;

    /// <summary>
    /// Opens the run: from the checkpoint when there is one, otherwise from the question. Restoring a checkpoint happens
    /// inside the resume call itself, before any step runs, so a failure there means the saved progress is unusable (it
    /// cannot be read, or it does not fit the graph). That is told apart from a step failing, which only shows once the
    /// run is being watched. When it happens the checkpoints are deleted and the run starts again, once.
    /// </summary>
    private async Task<StreamingRun> OpenAsync(RunContext context, CheckpointInfo? checkpoint, ResearchState initial, Action<RunEvent> publish, CancellationToken ct)
    {
        if (checkpoint is not null)
        {
            try
            {
                return await InProcessExecution.ResumeStreamingAsync(ResearchWorkflow.Build(context), checkpoint, checkpoints, ct);
            }
            catch (Exception e) when (IsBadCheckpoint(e))
            {
                foreach (var key in await blobs.ListAsync($"checkpoints/{initial.RunId}/", CancellationToken.None))
                {
                    await blobs.DeleteAsync(key, CancellationToken.None);
                }

                var chat = new ChatLog(e => { publish(e with { At = time.GetUtcNow() }); return default; }, ChatLane.Plan, "restart", "Run");
                await chat.NoteAsync("The saved progress could not be restored, so the run started again.");
            }
        }

        // A new graph: the one the failed restore used stays owned by that attempt and cannot be used again.
        return await InProcessExecution.RunStreamingAsync(ResearchWorkflow.Build(context), initial, checkpoints, initial.RunId, ct);
    }
}
