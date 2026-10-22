using Gannet.Core.Events;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Workflow.Executors;

/// <summary>
/// Model step: the main model drives the search with the search and read_page tools, inside the budget.
/// The agent is a <see cref="ChatClientAgent"/> made with <c>AsAIAgent</c>. Its client is the run's model wrapped twice:
/// innermost a <see cref="UsageReportingChatClient"/> (one usage event per model call), then a
/// <see cref="FunctionInvokingChatClient"/> whose loop is capped, so a model that never stops calling tools still ends.
/// </summary>
public sealed class SearchAgentExecutor(RunContext run) : Executor<ResearchState, ResearchState>(ExecutorIds.SearchAgent)
{
    /// <summary>Iterations of the tool loop allowed beyond one per search and one per page read.</summary>
    internal const int ExtraIterations = 3;

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        if (!run.Main.Capabilities.CanRunAgentMode)
        {
            throw new ResearchGuardException(ExecutorIds.SearchAgent, "The main model cannot call tools, or its context is too small, so it cannot drive the search. Use fixed mode or pick another model.");
        }

        var plan = state.Plan ?? throw new InvalidOperationException("The search step needs a plan.");
        var emit = run.EmitterFor(context, cancellationToken);
        var session = new SearchSession(run, state, emit);
        var chat = new ChatLog(emit, ChatLane.Search, $"search-{state.Round}", state.Round == 0 ? "Search" : $"Search, round {state.Round}");
        using var tools = new SearchTools(session, chat, run.Concurrency);

        var prompt = run.Prompts.Render("searcher", new Dictionary<string, object?>
        {
            ["question"] = state.Question,
            ["objectives"] = ExecutorText.Bullets(plan.Objectives),
            ["queries"] = ExecutorText.Bullets(state.PendingQueries.Select(q => $"{q.Query} ({q.Purpose})")),
            ["max_searches"] = run.Budget.MaxSearches,
            ["max_pages"] = session.PagesLeft,
        });
        await chat.InstructionsAsync(prompt.System);
        await chat.InputAsync(prompt.User);

        var usage = new UsageReportingChatClient(run.Main.Client, "search", run.Main.Name, emit);
        var client = new ChatClientBuilder(usage)
            .UseFunctionInvocation(configure: loop =>
            {
                loop.MaximumIterationsPerRequest = run.Budget.MaxSearches + run.Budget.MaxPages + ExtraIterations;
                loop.AllowConcurrentInvocation = true;
            })
            .Build();

        AIAgent agent = client.AsAIAgent(
            instructions: prompt.System,
            name: "searcher",
            tools:
            [
                AIFunctionFactory.Create(tools.SearchAsync, "search"),
                AIFunctionFactory.Create(tools.ReadPageAsync, "read_page"),
            ]);

        var response = await agent.RunAsync(prompt.User, cancellationToken: cancellationToken);
        if (response.Text.Length > 0)
        {
            await chat.ReplyAsync(response.Text);
        }

        // Tokens are counted per call, as each call completes, so the exception's totals are the same tokens and the
        // run does not add them again.
        var spent = usage.Totals;
        if (usage.LastFinishReason == ChatFinishReason.Length)
        {
            throw new ModelOutputException("search", "The search step's model answer was cut off at its output limit.", spent.InputTokens, spent.OutputTokens);
        }

        if (usage.LastFinishReason == ChatFinishReason.ContentFilter)
        {
            throw new ModelOutputException("search", "The search step's model answer was stopped by the provider, which reported a content filter or a reason gannet does not recognise.", spent.InputTokens, spent.OutputTokens);
        }

        return session.ApplyTo(state) with
        {
            PendingQueries = [],
            SearchAgain = false,
            Usage = state.Usage.Add(spent),
        };
    }
}
