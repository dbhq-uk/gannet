using Gannet.Core.Domain;
using Gannet.Research.Workflow.Executors;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow;

/// <summary>
/// The research graph:
///
///   plan -> [mode] -> search-agent | fixed-search -> score -> extract -> gap-check
///   gap-check -> [search again] -> the same search step   (at most MaxRounds times)
///   gap-check -> [done] -> write -> assemble -> output
/// </summary>
public static class ResearchWorkflow
{
    public static Microsoft.Agents.AI.Workflows.Workflow Build(RunContext run)
    {
        var plan = new PlanExecutor(run);
        var agent = new SearchAgentExecutor(run);
        var fixedSearch = new FixedSearchExecutor(run);
        var score = new ScoreExecutor(run);
        var extract = new ExtractExecutor(run);
        var gap = new GapCheckExecutor(run);
        var write = new WriteExecutor(run);
        var assemble = new AssembleExecutor(run);

        return new WorkflowBuilder(plan)
            .WithName("gannet-research")
            .AddSwitch(plan, sw => sw
                .AddCase<ResearchState>(s => s is { Mode: ResearchMode.Agent }, agent)
                .AddCase<ResearchState>(s => s is { Mode: ResearchMode.Fixed }, fixedSearch))
            .AddEdge(agent, score)
            .AddEdge(fixedSearch, score)
            .AddEdge(score, extract)
            .AddEdge(extract, gap)
            .AddSwitch(gap, sw => sw
                .AddCase<ResearchState>(s => s is { SearchAgain: true, Mode: ResearchMode.Agent }, agent)
                .AddCase<ResearchState>(s => s is { SearchAgain: true, Mode: ResearchMode.Fixed }, fixedSearch)
                .AddCase<ResearchState>(s => s is { SearchAgain: false }, write))
            .AddEdge(write, assemble)
            .WithOutputFrom(assemble)
            .Build();
    }
}
