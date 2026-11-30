using Gannet.Core.Events;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>
/// Code step: scores each new source by its address and decides whether it is used. It sets the score and the
/// included flag only and never removes a source, because source IDs must keep pointing at the same page.
/// </summary>
public sealed class ScoreExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.Score)
{
    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        var emit = run.EmitterFor(context, cancellationToken);
        var sources = state.Sources.ToList();
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i].Score is not null)
            {
                continue;
            }

            var score = run.Credibility.Score(sources[i].Url);
            var included = score.Value >= run.Budget.MinCredibility;
            sources[i] = sources[i] with { Score = score, Included = included };
            await emit(new SourceScored(sources[i].Id, score.Value, score.Level, included, score.Rules));
        }

        return state with { Sources = sources };
    }
}
