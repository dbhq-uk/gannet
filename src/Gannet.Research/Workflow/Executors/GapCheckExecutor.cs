using Gannet.Core.Domain;
using Gannet.Core.Events;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>Model step: compares the findings with the question and decides whether to search one more round.</summary>
public sealed class GapCheckExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.GapCheck)
{
    private const int ReserveTokens = 2500;

    // The gap check's answer is model text that reaches prompts and saved records, so it is one line and bounded.
    internal const int MaxGaps = 10;
    internal const int MaxGapCharacters = 300;

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        var usage = state.Usage;

        if (state.Round < run.Budget.MaxRounds)
        {
            var emit = run.EmitterFor(context, cancellationToken);
            var (findings, _) = ExecutorText.FindingsBySource(state, ExecutorText.CharactersFor(run.Main, ReserveTokens));
            var prompt = run.Prompts.Render("gap-checker", new Dictionary<string, object?>
            {
                ["question"] = state.Question,
                ["objectives"] = ExecutorText.Bullets(state.Plan?.Objectives ?? []),
                ["searches"] = ExecutorText.Bullets(state.SearchesRun),
                ["findings"] = findings.Length == 0 ? "(none yet)" : findings,
                ["max_queries"] = run.Budget.MaxSearches,
            });

            // The findings are the model's own words and already saved, so the input is saved as it is.
            var chat = new ChatLog(emit, ChatLane.Plan, $"gap-{state.Round}", state.Round == 0 ? "Gap check" : $"Gap check, round {state.Round}");
            await chat.InstructionsAsync(prompt.System);
            await chat.InputAsync(prompt.User);

            // One usage event per model call, as each completes. The exception's own totals are the same tokens.
            var result = await StructuredCall.GetAsync<GapResult>(run.Main.Client, prompt, ExecutorIds.GapCheck, cancellationToken, chat, async (input, output) =>
            {
                usage = usage.Add(input, output);
                await emit(new ModelUsage(ExecutorIds.GapCheck, run.Main.Name, input, output));
            });

            // Searches are budgeted per round (ResearchBudget), so a follow-up round may use the whole search budget again.
            var seen = state.SearchesRun
                .Concat(state.PendingQueries.Select(q => q.Query))
                .Select(s => ExecutorText.OneLine(s, PlanExecutor.MaxQueryCharacters))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var followUps = result.Value.FollowUpQueries
                .Select(q => new PlannedQuery(ExecutorText.OneLine(q.Query, PlanExecutor.MaxQueryCharacters), ExecutorText.OneLine(q.Purpose, PlanExecutor.MaxPurposeCharacters)))
                .Where(q => q.Query.Length > 0 && seen.Add(q.Query))
                .Take(run.Budget.MaxSearches)
                .ToList();
            var gaps = result.Value.Gaps
                .Select(g => ExecutorText.OneLine(g, MaxGapCharacters))
                .Where(g => g.Length > 0)
                .Take(MaxGaps)
                .ToList();

            await emit(new GapChecked(state.Round, gaps, followUps, followUps.Count > 0));
            if (followUps.Count > 0)
            {
                return state with { SearchAgain = true, Round = state.Round + 1, PendingQueries = followUps, Usage = usage };
            }
        }

        var withFindings = state.Findings.Select(f => f.Source).ToHashSet();
        var usable = state.Sources.Count(s => s.Included && s.ExtractedFromPage && withFindings.Contains(s.Id));
        if (usable < 2)
        {
            // Only a source whose page was read has findings, so a run that found more sources than it could read
            // was stopped by its page budget, and says so.
            var unread = state.Sources.Any(s => s.Included && !s.PageRead);
            var hint = unread && state.PagesRead >= run.Budget.MaxPages
                ? " Only pages the run read are cited, and the page budget was spent: try more pages in total."
                : " Try a broader question, another search service, or a lower minimum credibility.";
            throw new ResearchGuardException(ExecutorIds.GapCheck,
                (usable == 0 ? "No usable sources were found;" : "Only 1 usable source was found;") + " at least 2 are needed." + hint);
        }

        return state with { SearchAgain = false, PendingQueries = [], Usage = usage };
    }
}
