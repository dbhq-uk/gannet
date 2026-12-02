using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Text;
using Gannet.Core.Citations;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Workflow.Executors;

/// <summary>
/// Model step (main model): one streamed call per outline section, at most three at once. The writer cites source IDs
/// and code then checks every citation against the sources the writer was given, so nothing else survives. A section
/// that fails, is filtered or ends without finishing is dropped and the others carry on; a key or quota failure ends
/// the step, because every other section would fail the same way.
/// </summary>
public sealed class WriteExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.Write)
{
    private const int MinimumWords = 200;
    private const int MinimumSectionCharacters = 50;
    private const int ReserveTokens = 3000;
    private const int MaxParallelSections = 3;

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        var emit = run.EmitterFor(context, cancellationToken);
        var outline = (state.Plan?.Outline ?? ["Findings"]).Take(run.Budget.MaxSections).ToList();

        // Every section is given the same findings, so the set of sources the writer was given is the same for each:
        // exactly the ones that fit in the prompt. That set, and no other, is what a citation is checked against.
        var (findings, given) = ExecutorText.FindingsBySource(state, ExecutorText.CharactersFor(run.Main, ReserveTokens));
        var written = new ConcurrentDictionary<int, ReportSection>();
        var step = new StepState(state.Usage);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var limit = new SemaphoreSlim(Math.Max(1, Math.Min(run.Concurrency, MaxParallelSections)));
        await Task.WhenAll(outline.Select(async (title, index) =>
        {
            try
            {
                await limit.WaitAsync(stop.Token);
                try
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var section = await WriteOneAsync(state.Question, title, index, outline, findings, given, emit, step, stop.Token);
                    if (section is not null)
                    {
                        written[index] = section;
                    }
                }
                finally
                {
                    limit.Release();
                }
            }
            catch (ServiceException e) when (e is AuthRequiredException or QuotaExhaustedException)
            {
                step.Fail(e);
                await stop.CancelAsync();
            }
            catch (OperationCanceledException) when (step.Failed && !cancellationToken.IsCancellationRequested)
            {
                // Another section's key or quota failure stopped this one.
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Anything gannet did not expect: stop the other sections now, so they spend no more tokens, and let ThrowIfFailed throw this.
                step.Fail(e);
                await stop.CancelAsync();
            }
        }));

        step.ThrowIfFailed();

        return state with
        {
            Sections = [.. written.OrderBy(w => w.Key).Select(w => w.Value)],
            Usage = step.Usage,
        };
    }

    private async Task<ReportSection?> WriteOneAsync(string question, string title, int index, IReadOnlyList<string> outline, string findings, IReadOnlySet<SourceId> given, Func<RunEvent, ValueTask> emit, StepState step, CancellationToken ct)
    {
        var prompt = run.Prompts.Render("writer", new Dictionary<string, object?>
        {
            ["question"] = question,
            ["section"] = title,
            ["min_words"] = MinimumWords,
            ["other_sections"] = string.Join(", ", outline.Where(t => t != title).DefaultIfEmpty("None")),
            ["findings"] = findings.Length == 0 ? "(no findings)" : findings,
        });

        // Written before the run was stopped: reuse the text, with no model call. The two events are sent again because the
        // saved event log can lag behind (a hard stop) and the Run page and the progress count read events. No ModelUsage.
        var fingerprint = StepProgress.Fingerprint(prompt.System, prompt.User);
        if (run.Progress is not null && await run.Progress.GetSectionAsync(index, fingerprint) is { } saved)
        {
            await emit(new SectionStarted(index, outline.Count, title));
            await emit(new SectionWritten(index, title, saved.Markdown.Length));
            return saved;
        }

        await emit(new SectionStarted(index, outline.Count, title));

        // The findings are the model's own words and already saved, so the instructions and the input are saved as they are.
        var chat = new ChatLog(emit, ChatLane.Write, $"write-{index}", title);
        await chat.InstructionsAsync(prompt.System);
        await chat.InputAsync(prompt.User);

        // Reports each call's tokens as the call ends, also when the stream fails part-way, and keeps how the stream ended.
        var client = new UsageReportingChatClient(run.Main.Client, "write", run.Main.Name, emit);
        var text = new StringBuilder();
        string? dropped = null;
        List<ChatMessage> messages = [new(ChatRole.System, prompt.System), new(ChatRole.User, prompt.User)];
        try
        {
            await foreach (var update in client.GetStreamingResponseAsync(messages, cancellationToken: ct))
            {
                if (!string.IsNullOrEmpty(update.Text))
                {
                    text.Append(update.Text);
                    await emit(new SectionDelta(index, update.Text));
                }
            }
        }
        catch (ServiceException e) when (e is not (AuthRequiredException or QuotaExhaustedException))
        {
            dropped = $"The model service reported '{e.ErrorKind}', so this section was dropped.";
        }
        catch (ModelOutputException)
        {
            dropped = "The model's answer could not be used, so this section was dropped.";
        }
        finally
        {
            step.AddUsage(client.Totals);
        }

        // The SDKs end a stream silently when an error arrives part-way, so how the stream ended is checked, not assumed.
        string? note = null;
        if (dropped is null)
        {
            var finish = client.LastFinishReason;
            if (finish is null)
            {
                dropped = "The model's answer ended without finishing; the section was dropped.";
            }
            else if (finish == ChatFinishReason.Length)
            {
                note = "The section was cut off at the model's output limit.";
            }
            else if (finish != ChatFinishReason.Stop)
            {
                dropped = "The model's answer was stopped by the provider, which reported a content filter or a reason gannet does not recognise, so the section was dropped.";
            }
        }

        if (dropped is not null)
        {
            await chat.NoteAsync(dropped);
            await emit(new SectionWritten(index, title, 0));
            return null;
        }

        var check = CitationChecker.Check(text.ToString(), given);
        foreach (var removed in check.Removed)
        {
            await emit(new CitationRemoved(title, removed.Text, removed.Reason));
        }

        await chat.ReplyAsync(ExecutorText.SavedReply(check.Markdown));
        if (note is not null)
        {
            await chat.NoteAsync(note);
        }

        await emit(new SectionWritten(index, title, check.Markdown.Length));
        if (check.Markdown.Trim().Length < MinimumSectionCharacters)
        {
            return null;
        }

        var section = new ReportSection(title, check.Markdown.Trim());
        if (run.Progress is not null)
        {
            await run.Progress.SaveSectionAsync(index, fingerprint, section);
        }

        return section;
    }

    /// <summary>What the parallel sections share: the running usage, and the first key or quota failure.</summary>
    private sealed class StepState(UsageTotals usage)
    {
        private readonly object gate = new();
        private ExceptionDispatchInfo? failure;

        public UsageTotals Usage
        {
            get
            {
                lock (gate)
                {
                    return usage;
                }
            }
        }

        public bool Failed
        {
            get
            {
                lock (gate)
                {
                    return failure is not null;
                }
            }
        }

        public void AddUsage(UsageTotals spent)
        {
            lock (gate)
            {
                usage = usage.Add(spent);
            }
        }

        public void Fail(Exception e)
        {
            lock (gate)
            {
                failure ??= ExceptionDispatchInfo.Capture(e);
            }
        }

        public void ThrowIfFailed()
        {
            ExceptionDispatchInfo? captured;
            lock (gate)
            {
                captured = failure;
            }

            captured?.Throw();
        }
    }
}
