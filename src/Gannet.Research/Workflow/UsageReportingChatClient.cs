using Gannet.Core.Domain;
using Gannet.Core.Events;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Workflow;

/// <summary>
/// Sits directly above a model's client, below the function-invoking loop, and emits one <see cref="ModelUsage"/> event
/// as each underlying model call completes. A run that fails part-way through an agent's loop has then still recorded
/// every call it made. It also keeps the running totals and the finish reason of the last call, so the caller can check
/// how the model ended. It never disposes the client it wraps: that client belongs to the run.
/// </summary>
internal sealed class UsageReportingChatClient(IChatClient inner, string step, string model, Func<RunEvent, ValueTask> emit) : DelegatingChatClient(inner)
{
    private readonly object gate = new();
    private UsageTotals totals = UsageTotals.Zero;
    private ChatFinishReason? lastFinish;

    public UsageTotals Totals
    {
        get
        {
            lock (gate)
            {
                return totals;
            }
        }
    }

    /// <summary>How the most recent model call ended; null before any call.</summary>
    public ChatFinishReason? LastFinishReason
    {
        get
        {
            lock (gate)
            {
                return lastFinish;
            }
        }
    }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        await ReportAsync(response.Usage?.InputTokenCount ?? 0, response.Usage?.OutputTokenCount ?? 0, response.FinishReason);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        long input = 0, output = 0;
        ChatFinishReason? finish = null;
        var seen = false;
        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                foreach (var usage in update.Contents.OfType<UsageContent>())
                {
                    input += usage.Details.InputTokenCount ?? 0;
                    output += usage.Details.OutputTokenCount ?? 0;
                    seen = true;
                }

                finish = update.FinishReason ?? finish;
                yield return update;
            }
        }
        finally
        {
            // Also when the stream fails part-way: the tokens it reported were spent. A call that reported nothing is not counted.
            if (seen || finish is not null)
            {
                await ReportAsync(input, output, finish);
            }
        }
    }

    private async ValueTask ReportAsync(long input, long output, ChatFinishReason? finish)
    {
        lock (gate)
        {
            totals = totals.Add(input, output);
            lastFinish = finish;
        }

        await emit(new ModelUsage(step, model, input, output));
    }
}
