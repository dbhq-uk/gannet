using System.Runtime.ExceptionServices;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>
/// Model step (fast model): one call per included source whose page was read and that is not yet extracted, each
/// finding tied to the source it came from. A source whose page was not read gives no findings, so every citation rests
/// on a page the run read: its search result was a lead for the search step, not evidence. It stays unextracted, so a
/// page read in a later round is still extracted. A source's own failure gives it no findings and the step carries
/// on. A key or quota failure ends the step, because every other source would fail the same way.
/// </summary>
public sealed class ExtractExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.Extract)
{
    internal const int MaxFindingsPerSource = 8;
    internal const int MaxFindingCharacters = 300;
    private const int ReserveTokens = 1500;

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        // A source extracted by 1.0.0, perhaps from its snippet, is extracted again once its page is read.
        var targets = state.Sources.Where(s => s.Included && s.PageRead && !(s.Extracted && s.ExtractedFromPage)).ToList();
        if (targets.Count == 0)
        {
            return state;
        }

        var emit = run.EmitterFor(context, cancellationToken);
        // A resumed run holds no page text, so a page already paid for is read again through the session: the same rules
        // as the search step (a free re-read, then the page store).
        var session = new SearchSession(run, state, emit);
        var step = new StepState(state.Usage);
        var maxCharacters = Math.Min(run.MaxPageCharacters, ExecutorText.CharactersFor(run.Fast, ReserveTokens));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var limit = new SemaphoreSlim(Math.Max(1, run.Concurrency));
        var results = await Task.WhenAll(targets.Select(async source =>
        {
            try
            {
                await limit.WaitAsync(stop.Token);
                try
                {
                    stop.Token.ThrowIfCancellationRequested();
                    return await ExtractOneAsync(source, state.Question, session, emit, maxCharacters, step, stop.Token);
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
                return [];
            }
            catch (OperationCanceledException) when (step.Failed && !cancellationToken.IsCancellationRequested)
            {
                // Another source's key or quota failure stopped this one.
                return [];
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Anything gannet did not expect: stop the other sources now, so they spend no more tokens, and let ThrowIfFailed throw this.
                step.Fail(e);
                await stop.CancelAsync();
                return [];
            }
        }));

        step.ThrowIfFailed();

        var applied = session.ApplyTo(state);
        var done = targets.Select(t => t.Id).ToHashSet();
        return applied with
        {
            Sources = [.. applied.Sources.Select(s => done.Contains(s.Id) ? s with { Extracted = true, ExtractedFromPage = true } : s)],
            // A source extracted again replaces its old findings rather than adding to them.
            Findings = [.. state.Findings.Where(f => !done.Contains(f.Source)), .. targets.Zip(results).OrderBy(x => x.First.Id.Number).SelectMany(x => x.Second.Select(text => new Finding(x.First.Id, text)))],
            Usage = step.Usage,
        };
    }

    private async Task<IReadOnlyList<string>> ExtractOneAsync(Source source, string question, SearchSession session, Func<RunEvent, ValueTask> emit, int maxCharacters, StepState step, CancellationToken ct)
    {
        // Done before the run was stopped and saved when it finished: use the findings with no read and no model call. The
        // event is sent again because the saved event log can lag behind (a hard stop), and the Run page and the progress
        // count read events. It is not a model call, so no ModelUsage.
        if (run.Progress is not null && await run.Progress.GetFindingsAsync(source) is { } saved)
        {
            await emit(new FindingsExtracted(source.Id, saved));
            return saved;
        }

        var (findings, final) = await ExtractFreshAsync(source, question, session, emit, maxCharacters, step, ct);
        if (final && run.Progress is not null)
        {
            await run.Progress.SaveFindingsAsync(source, findings);
        }

        return findings;
    }

    /// <summary>The findings, and whether they are the final answer for this source. A failure (no text, an unreadable answer, a service error) gives none and is not final, so a resume tries the source again.</summary>
    private async Task<(IReadOnlyList<string> Findings, bool Final)> ExtractFreshAsync(Source source, string question, SearchSession session, Func<RunEvent, ValueTask> emit, int maxCharacters, StepState step, CancellationToken ct)
    {
        var chat = new ChatLog(emit, ChatLane.Read, $"read-{source.Id}", $"{source.Id} {source.Title}");
        var text = await TextForAsync(source, session, ct);
        if (string.IsNullOrWhiteSpace(text))
        {
            await chat.NoteAsync("This source's page could not be read again, so it has no findings.");
            await emit(new FindingsExtracted(source.Id, []));
            return ([], false);
        }

        var kept = ExecutorText.Cut(text, maxCharacters);
        var values = new Dictionary<string, object?>
        {
            ["question"] = question,
            ["title"] = source.Title,
            ["url"] = source.Url,
            ["text"] = kept,
        };
        var prompt = run.Prompts.Render("extractor", values);
        var redacted = $"{source.Id} {source.Title}: page text ({kept.Length} characters); page text not kept";
        await chat.InstructionsAsync(prompt.System);
        await chat.InputWithResultTextAsync(prompt.User, redacted);

        IReadOnlyList<string> findings;
        var final = true;
        try
        {
            var result = await StructuredCall.GetAsync<FindingsResult>(run.Fast.Client, prompt, "extract", ct, chat, async (input, output) =>
            {
                step.AddUsage(input, output);
                await emit(new ModelUsage("extract", run.Fast.Name, input, output));
            });
            findings = Clean(result.Value.Findings);
        }
        catch (ModelOutputException)
        {
            // Its tokens were reported call by call, so they are not added again.
            await chat.NoteAsync("The extractor's answer could not be read, so this source has no findings.");
            findings = [];
            final = false;
        }
        catch (ServiceException e) when (e is not (AuthRequiredException or QuotaExhaustedException))
        {
            await chat.NoteAsync($"The model service reported '{e.ErrorKind}', so this source has no findings.");
            findings = [];
            final = false;
        }

        await emit(new FindingsExtracted(source.Id, findings));
        return (findings, final);
    }

    /// <summary>One clean line each, at most 300 characters, empty and repeated ones dropped, and at most eight kept.</summary>
    private static List<string> Clean(IEnumerable<string>? findings) =>
    [
        .. (findings ?? [])
            .Select(f => ExecutorText.OneLine(f, MaxFindingCharacters))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxFindingsPerSource),
    ];

    /// <summary>The page text from memory, or after a resume, read again through the session. Never the search snippet.</summary>
    private async Task<string?> TextForAsync(Source source, SearchSession session, CancellationToken ct)
    {
        if (run.TryGetPage(source.Id, out var page))
        {
            return page;
        }

        var read = await session.ReadAsync(source.Id, ct);
        return read.Ok ? read.Text : null;
    }

    /// <summary>What the parallel calls share: the running usage, and the first key or quota failure.</summary>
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

        public void AddUsage(long input, long output)
        {
            lock (gate)
            {
                usage = usage.Add(input, output);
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
