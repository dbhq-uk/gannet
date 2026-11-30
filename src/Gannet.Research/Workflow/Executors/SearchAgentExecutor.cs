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

    public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        if (!run.Main.Capabilities.CanRunAgentMode)
        {
            throw new ResearchGuardException(ExecutorIds.SearchAgent, "The main model cannot call tools, or its context is too small, so it cannot drive the search. Use fixed mode or pick another model.");
        }

        var plan = state.Plan ?? throw new InvalidOperationException("The search step needs a plan.");
        var emit = run.EmitterFor(context, cancellationToken);
        var session = new SearchSession(run, state, emit);

        // Pages are per run, so this round gets an even share of what is left. The session enforces it for the tools, and the prompt shows it.
        session.LimitPagesThisStep(session.RoundPageShare(state.Round, run.Budget.MaxRounds));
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
                loop.MaximumIterationsPerRequest = session.SearchesLeft + session.PagesLeft + ExtraIterations;

                // A call with malformed arguments is answered with an error the model can read. The default of three in a
                // row would rethrow and lose the step's sources, so the iteration cap is made the only stop.
                loop.MaximumConsecutiveErrorsPerRequest = loop.MaximumIterationsPerRequest;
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
        var after = session.ApplyTo(state);
        var searches = run.Budget.MaxSearches - session.SearchesLeft;
        var pages = after.PagesRead - state.PagesRead;
        var finished = $"Search finished: {searches} {(searches == 1 ? "search" : "searches")} run, {pages} {(pages == 1 ? "page" : "pages")} read.";

        // The final reply can quote a page, so it goes out live only; the saved chat gets gannet's own summary. A reply cut
        // off at the output limit is not used at all, and a tool call cut off with it simply did not run: the step ends
        // normally with the sources it has, because they are what the step is for.
        var finish = usage.LastFinishReason;
        if (response.Text.Length > 0 && finish != ChatFinishReason.Length)
        {
            await chat.ReplyWithResultTextAsync(response.Text, finished);
        }
        else
        {
            await chat.NoteAsync(finished);
        }

        // Tokens are counted per call, as each call completes, so the exception's totals are the same tokens and the
        // run does not add them again.
        var spent = usage.Totals;
        if (finish == ChatFinishReason.ContentFilter)
        {
            throw new ModelOutputException("search", "The search step's model answer was stopped by the provider, which reported a content filter or a reason gannet does not recognise.", spent.InputTokens, spent.OutputTokens);
        }

        return after with
        {
            PendingQueries = [],
            SearchAgain = false,
            Usage = state.Usage.Add(spent),
        };
    }
}
