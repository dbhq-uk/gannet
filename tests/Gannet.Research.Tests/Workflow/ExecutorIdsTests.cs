using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

public class ExecutorIdsTests
{
    [Fact]
    public void Executor_ids_never_change()
    {
        // AGENTS.md rule 3: checkpoint resume matches executors by ID, so a rename breaks every interrupted run.
        // If this test fails, restore the value; do not edit the list.
        var ids = typeof(ExecutorIds).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["assemble", "extract", "fixed-search", "gap-check", "plan", "score", "search-agent", "write"], ids);
    }
}
