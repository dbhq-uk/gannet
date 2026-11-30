using Gannet.Core.Events;
using Gannet.Research.Workflow;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Tests.Workflow;

internal sealed record WorkflowResult(ResearchState? Output, List<RunEvent> Events, Exception? Error);

internal static class WorkflowRunner
{
    public static async Task<WorkflowResult> RunAsync(Microsoft.Agents.AI.Workflows.Workflow workflow, ResearchState input, Action<RunEvent>? onEvent = null)
    {
        var events = new List<RunEvent>();
        await using var run = await InProcessExecution.RunStreamingAsync(workflow, input);
        await foreach (var evt in run.WatchStreamAsync())
        {
            switch (evt)
            {
                case GannetWorkflowEvent g:
                    events.Add(g.RunEvent);
                    onEvent?.Invoke(g.RunEvent);
                    break;
                case WorkflowOutputEvent { Data: ResearchState state }:
                    return new WorkflowResult(state, events, null);
                case ExecutorFailedEvent f:
                    return new WorkflowResult(null, events, f.Data as Exception ?? new InvalidOperationException(f.ExecutorId));
                case WorkflowErrorEvent e:
                    return new WorkflowResult(null, events, e.Exception);
            }
        }

        return new WorkflowResult(null, events, new InvalidOperationException("The workflow ended without output."));
    }
}
