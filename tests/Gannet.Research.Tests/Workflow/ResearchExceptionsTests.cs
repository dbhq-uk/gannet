using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

public class ResearchExceptionsTests
{
    [Fact]
    public void A_guard_exception_carries_its_step_and_its_reason_as_the_message()
    {
        var e = new ResearchGuardException("search", "No search service is configured.");
        Assert.Equal("search", e.Step);
        Assert.Equal("No search service is configured.", e.Message);
    }

    [Fact]
    public void A_model_output_exception_carries_its_step_and_message()
    {
        var e = new ModelOutputException("plan", "The planner did not return JSON.");
        Assert.Equal("plan", e.Step);
        Assert.Equal("The planner did not return JSON.", e.Message);
    }
}
