using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>
/// Code step used when the main model cannot drive the search (no tool calling, or under 16k context):
/// the same tools as the agent, in a set order.
/// </summary>
public sealed class FixedSearchExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.FixedSearch)
{
    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        var emit = run.EmitterFor(context, cancellationToken);
        var session = new SearchSession(run, state, emit);
        var before = state.Sources.Select(s => s.Id).ToHashSet();

        foreach (var query in state.PendingQueries.Take(run.Budget.MaxSearches))
        {
            await session.SearchAsync(query.Query, query.Purpose, cancellationToken);
        }

        // Pages are per run: this round gets an even share of what is left, so unused pages roll forward.
        var quota = session.RoundPageShare(state.Round, run.Budget.MaxRounds);
        var toRead = session.Sources.Where(s => !before.Contains(s.Id) && !s.PageRead).Take(quota).ToList();
        using var limit = new SemaphoreSlim(Math.Max(1, run.Concurrency));
        await Task.WhenAll(toRead.Select(async source =>
        {
            await limit.WaitAsync(cancellationToken);
            try
            {
                await session.ReadAsync(source.Id, cancellationToken);
            }
            catch (BudgetSpentException)
            {
                // Another read used the last page; nothing to do.
            }
            finally
            {
                limit.Release();
            }
        }));

        return session.ApplyTo(state) with { PendingQueries = [], SearchAgain = false };
    }
}
