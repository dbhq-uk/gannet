using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Tests.Workflow;

public class EventTimingTests
{
    // A wall-clock bound is unavoidable here: it only matters if events are held until the end of the superstep,
    // in which case the test fails anyway. It is kept well above any machine load.
    private static readonly TimeSpan HeldEventsBound = TimeSpan.FromSeconds(60);

    private sealed class ProbeEvent(string data) : WorkflowEvent(data);

    [YieldsOutput(typeof(string))]
    private sealed class ProbeExecutor(TaskCompletionSource seen) : Executor<string>("probe")
    {
        public override async ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            await context.AddEventAsync(new ProbeEvent("before"), cancellationToken);
            // If events were held until the end of the superstep, the watcher could never see "before" while we wait here.
            await seen.Task.WaitAsync(HeldEventsBound, cancellationToken);
            await context.YieldOutputAsync("done", cancellationToken);
        }
    }

    [Fact]
    public async Task Custom_events_reach_the_watcher_while_the_executor_is_still_running()
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new ProbeExecutor(seen);
        var workflow = new WorkflowBuilder(probe).WithOutputFrom(probe).Build();

        string? output = null;
        await using var run = await InProcessExecution.RunStreamingAsync(workflow, "go");
        await foreach (var evt in run.WatchStreamAsync())
        {
            switch (evt)
            {
                case ProbeEvent:
                    seen.TrySetResult();
                    break;
                case WorkflowOutputEvent o:
                    output = o.Data as string;
                    break;
                case WorkflowErrorEvent e:
                    Assert.Fail($"Workflow failed: {e.Exception}");
                    break;
            }

            if (output is not null)
            {
                break;
            }
        }

        Assert.Equal("done", output);
    }
}
