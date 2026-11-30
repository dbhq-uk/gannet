using Gannet.Core.Domain;
using Gannet.Core.Events;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>Model step: turns the question into objectives, first searches and a report outline.</summary>
public sealed class PlanExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.Plan)
{
    // The plan is model output that reaches prompts, headings and saved records, so every part is one line and bounded.
    internal const int MaxTopicCharacters = 200;
    internal const int MaxObjectives = 5;
    internal const int MaxObjectiveCharacters = 300;
    internal const int MaxQueryCharacters = 200;
    internal const int MaxPurposeCharacters = 200;
    internal const int MaxSectionTitleCharacters = 120;

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        if (state.Plan is not null)
        {
            run.PlanKnown?.Invoke(state.Plan);
            return state;
        }

        var emit = run.EmitterFor(context, cancellationToken);
        var budget = run.Budget;
        var prompt = run.Prompts.Render("planner", new Dictionary<string, object?>
        {
            ["question"] = state.Question,
            ["today"] = ExecutorText.Today(run.Time),
            ["max_queries"] = budget.MaxSearches,
            ["max_sections"] = budget.MaxSections,
        });

        var chat = new ChatLog(emit, ChatLane.Plan, "plan", "Planner");
        await chat.InstructionsAsync(prompt.System);
        await chat.InputAsync(prompt.User);

        // One usage event per model call, as each call completes, so the event log is the record of what was spent even
        // when a later call or the step fails. The exception's own totals are the same tokens and are not added again.
        var usage = state.Usage;
        var result = await StructuredCall.GetAsync<PlanResult>(run.Main.Client, prompt, "plan", cancellationToken, chat, async (input, output) =>
        {
            usage = usage.Add(input, output);
            await emit(new ModelUsage("plan", run.Main.Name, input, output));
        });

        var topic = ExecutorText.OneLine(result.Value.Topic, MaxTopicCharacters);
        var plan = new ResearchPlan(
            topic.Length == 0 ? ExecutorText.OneLine(state.Question, MaxTopicCharacters) : topic,
            [.. result.Value.Objectives.Select(o => ExecutorText.OneLine(o, MaxObjectiveCharacters)).Where(o => o.Length > 0).Take(MaxObjectives)],
            [.. result.Value.Queries
                .Select(q => new PlannedQuery(ExecutorText.OneLine(q.Query, MaxQueryCharacters), ExecutorText.OneLine(q.Purpose, MaxPurposeCharacters)))
                .Where(q => q.Query.Length > 0)
                .DistinctBy(q => q.Query, StringComparer.OrdinalIgnoreCase)
                .Take(budget.MaxSearches)],
            [.. result.Value.Outline.Select(o => ExecutorText.OneLine(o, MaxSectionTitleCharacters)).Where(o => o.Length > 0).Take(budget.MaxSections)]);

        if (plan.Queries.Count == 0)
        {
            throw new ResearchGuardException(ExecutorIds.Plan, "The plan has no search queries. Try rewording the question.");
        }

        if (plan.Outline.Count == 0)
        {
            plan = plan with { Outline = ["Findings"] };
        }

        run.PlanKnown?.Invoke(plan);
        await emit(new PlanReady(plan));
        return state with
        {
            Plan = plan,
            PendingQueries = plan.Queries,
            Usage = usage,
        };
    }
}
