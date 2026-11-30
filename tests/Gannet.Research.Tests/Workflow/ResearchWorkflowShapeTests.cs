using Gannet.Core.Domain;
using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

public class ResearchWorkflowShapeTests
{
    [Fact]
    public void The_graph_keeps_its_name_start_executors_and_edges()
    {
        // A checkpoint is restored onto this graph by name and executor ID (AGENTS.md rule 3). A change here can make every
        // interrupted run unresumable. If this test fails, a deliberate change needs a plan for old checkpoints first.
        using var h = new Harness(ResearchMode.Fixed, rounds: 1);
        var workflow = ResearchWorkflow.Build(h.Context);

        Assert.Equal("gannet-research", workflow.Name);
        Assert.Equal("plan", workflow.StartExecutorId);
        Assert.Equal(
            ["assemble", "extract", "fixed-search", "gap-check", "plan", "score", "search-agent", "write"],
            workflow.ReflectExecutors().Keys.Order(StringComparer.Ordinal).ToArray());

        var edges = workflow.ReflectEdges()
            .SelectMany(pair => pair.Value)
            .Select(e => $"{e.Kind}: {string.Join(",", e.Connection.SourceIds.Order(StringComparer.Ordinal))} -> {string.Join(",", e.Connection.SinkIds.Order(StringComparer.Ordinal))}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "Direct: extract -> gap-check",
                "Direct: fixed-search -> score",
                "Direct: score -> extract",
                "Direct: search-agent -> score",
                "Direct: write -> assemble",
                "FanOut: gap-check -> fixed-search,search-agent,write",
                "FanOut: plan -> fixed-search,search-agent",
            ],
            edges);
    }
}
