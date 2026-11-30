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
    TimeProvider time)
{
    // One checkpoint store for the process, shared by every run: it serialises its index writes with a lock per instance,
    // so a store per run could lose index entries (Task 31 review).
    private readonly CheckpointManager checkpoints = BlobCheckpointStore.CreateManager(blobs);

    internal CheckpointManager Checkpoints => checkpoints;

    public async Task<RunOutcome> RunAsync(RunRecord record, bool resume, Action<RunEvent> publish, CancellationToken ct)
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
        };

        var workflow = ResearchWorkflow.Build(context);
        var checkpoint = resume ? await checkpoints.GetLatestCheckpointAsync(record.Id, ct) : null;

        publish(new RunStarted(mode, main.Name, fast.Name, request.Search, request.Readers, checkpoint is not null) { At = time.GetUtcNow() });

        await using var run = checkpoint is not null
            ? await InProcessExecution.ResumeStreamingAsync(workflow, checkpoint, checkpoints, ct)
            : await InProcessExecution.RunStreamingAsync(workflow, new ResearchState { RunId = record.Id, Question = request.Question, Mode = mode }, checkpoints, record.Id, ct);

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
                    return new RunOutcome(final, mode);
                case ExecutorFailedEvent failed:
                    throw failed.Data as Exception ?? new InvalidOperationException($"The {failed.ExecutorId} step failed.");
                case WorkflowErrorEvent error:
                    throw error.Exception ?? new InvalidOperationException("The research workflow failed.");
            }
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException("The research workflow ended without a report.");
    }
}
