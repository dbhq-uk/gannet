using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class PlanExecutorTests
{
    private static Func<IReadOnlyList<ChatMessage>, ChatResponse> Plan(string topic, string objective, string query, string purpose, string section) =>
        _ => ScriptedChatClient.Text(System.Text.Json.JsonSerializer.Serialize(new
        {
            topic,
            objectives = new[] { objective },
            queries = new[] { new { query, purpose } },
            outline = new[] { section },
        }));

    [Fact]
    public async Task Plans_and_sets_the_first_searches()
    {
        using var h = new Harness();
        var (state, events) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        Assert.Equal(["gannet diving", "gannet colonies"], state.Plan!.Queries.Select(q => q.Query));
        Assert.Equal(state.Plan.Queries, state.PendingQueries);
        Assert.Equal(["Diving", "Colonies"], state.Plan.Outline);
        Assert.Contains(events, e => e is PlanReady);
        Assert.Contains(events, e => e is ModelUsage { Step: "plan" });
        Assert.Equal(1, state.Usage.Calls);
        Assert.Equal(
            [ChatEntryKind.Instructions, ChatEntryKind.Input, ChatEntryKind.Reply],
            events.OfType<ChatEntry>().Where(c => c.Lane == ChatLane.Plan).Select(c => c.Kind));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task State_usage_matches_the_sum_of_the_usage_events()
    {
        using var h = new Harness();
        var (state, events) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var usage = events.OfType<ModelUsage>().ToList();
        Assert.Equal(state.Usage.Calls, usage.Sum(u => u.Calls));
        Assert.Equal(state.Usage.InputTokens, usage.Sum(u => u.InputTokens));
        Assert.Equal(state.Usage.OutputTokens, usage.Sum(u => u.OutputTokens));
    }

    [Fact]
    public async Task An_answer_and_its_repair_give_two_usage_events_and_state_usage_matches()
    {
        using var h = new Harness();
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("not json", 11, 3), ScriptedChatClient.Text(ScriptedResearch.PlanJson, 20, 8)]);
        h.Overrides["planner"] = _ => answers.Dequeue();

        var (state, events) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var usage = events.OfType<ModelUsage>().ToList();
        Assert.Equal([(11L, 3L), (20L, 8L)], usage.Select(u => (u.InputTokens, u.OutputTokens)));
        Assert.All(usage, u => Assert.Equal(1, u.Calls));
        Assert.Equal(new UsageTotals(2, 31, 11), state.Usage);
    }

    [Fact]
    public async Task A_repair_call_that_throws_leaves_the_first_calls_usage_recorded()
    {
        using var h = new Harness();
        var calls = 0;
        h.Overrides["planner"] = _ => ++calls == 1
            ? ScriptedChatClient.Text("not json", 25, 6)
            : throw new ServiceFailedException("model", "The model service failed.");

        await Assert.ThrowsAsync<ServiceFailedException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));

        var usage = Assert.Single(h.AllEvents.OfType<ModelUsage>());
        Assert.Equal((25L, 6L, 1), (usage.InputTokens, usage.OutputTokens, usage.Calls));
    }

    [Fact]
    public async Task Plan_is_cut_to_the_budget()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""
            {"topic":"T","objectives":["1","2","3","4","5","6","7"],
             "queries":[{"query":"a","purpose":"p"},{"query":"b","purpose":"p"},{"query":"c","purpose":"p"},{"query":"d","purpose":"p"}],
             "outline":["A","B","C","D","E","F"]}
            """);
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        Assert.Equal(3, state.Plan!.Queries.Count);   // MaxSearches = 3 in the harness
        Assert.Equal(4, state.Plan.Outline.Count);    // MaxSections = 4
        Assert.Equal(5, state.Plan.Objectives.Count);
    }

    [Fact]
    public async Task A_plan_with_no_queries_stops_the_run()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""");
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));
        Assert.Equal("plan", error.Step);
    }

    [Fact]
    public async Task A_state_that_already_has_a_plan_passes_through()
    {
        using var h = new Harness();
        var planned = h.Initial with { Plan = new ResearchPlan("T", ["o"], [new PlannedQuery("q", "p")], ["A"]) };
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), planned);
        Assert.Equal("T", state.Plan!.Topic);
        Assert.Empty(h.Model.Calls);
    }

    [Fact]
    public async Task A_section_title_is_one_line_of_at_most_120_characters()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan("T", "o", "q", "p", "Line one\nline two " + new string('s', 300));
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var title = Assert.Single(state.Plan!.Outline);
        Assert.Equal(120, title.Length);
        Assert.StartsWith("Line one line two ", title, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', title);
    }

    [Fact]
    public async Task An_objective_is_one_line_of_at_most_300_characters()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan("T", "First\r\nsecond " + new string('o', 400), "q", "p", "A");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var objective = Assert.Single(state.Plan!.Objectives);
        Assert.Equal(300, objective.Length);
        Assert.StartsWith("First second ", objective, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', objective);
        Assert.DoesNotContain('\r', objective);
    }

    [Fact]
    public async Task A_search_query_is_one_line_of_at_most_200_characters()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan("T", "o", "gannet\ndiving " + new string('q', 300), "p", "A");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var query = Assert.Single(state.Plan!.Queries).Query;
        Assert.Equal(200, query.Length);
        Assert.StartsWith("gannet diving ", query, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', query);
    }

    [Fact]
    public async Task A_cut_never_ends_on_half_a_surrogate_pair()
    {
        using var h = new Harness();
        // 119 letters, then a 2-character emoji that straddles the 120 limit.
        h.Overrides["planner"] = Plan("T", "o", "q", "p", new string('a', 119) + "\U0001F426" + "tail");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var title = Assert.Single(state.Plan!.Outline);
        Assert.Equal(119, title.Length);
        Assert.False(char.IsHighSurrogate(title[^1]));
    }

    [Fact]
    public async Task A_value_that_is_only_whitespace_is_dropped()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""
            {"topic":"T","objectives":[" \n ","real"],"queries":[{"query":"  ","purpose":"p"},{"query":"q","purpose":"p"}],"outline":["\n","A"]}
            """);
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        Assert.Equal(["real"], state.Plan!.Objectives);
        Assert.Equal(["q"], state.Plan.Queries.Select(q => q.Query));
        Assert.Equal(["A"], state.Plan.Outline);
    }

    [Fact]
    public async Task A_failed_model_answer_still_reports_the_tokens_it_spent()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("this is not json", input: 40, output: 7);

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));

        // Two attempts (the answer and one repair): one usage event each, and the exception's totals are not added again.
        Assert.Equal(80, error.InputTokens);
        Assert.Equal(14, error.OutputTokens);
        var usage = h.AllEvents.OfType<ModelUsage>().ToList();
        Assert.Equal(2, usage.Count);
        Assert.All(usage, u =>
        {
            Assert.Equal("plan", u.Step);
            Assert.Equal((40L, 7L, 1), (u.InputTokens, u.OutputTokens, u.Calls));
        });
        Harness.AssertNoSentinelInEvents(h.AllEvents);
    }

    [Fact]
    public async Task A_plan_with_no_queries_still_reports_its_tokens()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""", input: 30, output: 9);

        await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));

        var usage = Assert.Single(h.AllEvents.OfType<ModelUsage>());
        Assert.Equal((30, 9), (usage.InputTokens, usage.OutputTokens));
    }

    [Fact]
    public void The_sentinel_check_names_the_event_type_and_never_repeats_the_text()
    {
        // A positive control: the check must fail when the sentinel is there, or a pass proves nothing.
        var chat = new ChatEntry("e#1", ChatLane.Read, "read", "Reader", ChatEntryKind.Input, "Text " + ScriptedResearch.PageSentinel);
        using var h = new Harness();

        var error = Assert.Throws<Xunit.Sdk.FailException>(() => Harness.AssertNoSentinelInEvents([chat]));
        Assert.Contains("ChatEntry", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ScriptedResearch.PageSentinel, error.Message, StringComparison.Ordinal);

        var viaState = Assert.Throws<Xunit.Sdk.FailException>(() => Harness.AssertNoSentinelSaved([chat], h.Initial));
        Assert.Contains("ChatEntry", viaState.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sentinel_check_names_the_run_state_and_never_repeats_the_text()
    {
        using var h = new Harness();
        var state = h.Initial with { Findings = [new Finding(new SourceId(1), ScriptedResearch.PageSentinel)] };

        var error = Assert.Throws<Xunit.Sdk.FailException>(() => Harness.AssertNoSentinelSaved([], state));

        Assert.Contains("run state", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ScriptedResearch.PageSentinel, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sentinel_check_ignores_transient_events()
    {
        // Transient events are never saved, so they may carry it.
        var live = new ChatEntryLive("e#1", ChatLane.Read, "read", "Reader", ChatEntryKind.Input, "Text " + ScriptedResearch.PageSentinel);
        Harness.AssertNoSentinelInEvents([live]);
        using var h = new Harness();
        Harness.AssertNoSentinelSaved([live], h.Initial);
    }

    [Fact]
    public async Task A_topic_is_one_line_of_at_most_200_characters()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan("Gannets\nand\r\ndiving " + new string('t', 300), "o", "q", "p", "A");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        Assert.Equal(200, state.Plan!.Topic.Length);
        Assert.StartsWith("Gannets and diving ", state.Plan.Topic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_topic_falls_back_to_the_question_cut_to_one_short_line()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan(" \n ", "o", "q", "p", "A");
        var question = "How do gannets\ndive? " + new string('w', 300);

        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial with { Question = question });

        Assert.Equal(200, state.Plan!.Topic.Length);
        Assert.StartsWith("How do gannets dive? ", state.Plan.Topic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_purpose_is_one_line_of_at_most_200_characters()
    {
        using var h = new Harness();
        h.Overrides["planner"] = Plan("T", "o", "q", "why\nbecause " + new string('p', 300), "A");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        var purpose = Assert.Single(state.Plan!.Queries).Purpose;
        Assert.Equal(200, purpose.Length);
        Assert.StartsWith("why because ", purpose, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Control_and_direction_override_characters_are_stripped()
    {
        using var h = new Harness();
        // NUL, ESC, DEL, then the bidi embeddings, overrides and isolates (U+202A to U+202E, U+2066 to U+2069).
        h.Overrides["planner"] = Plan("T\u0000", "ob\u001bj", "gan\u007fnet \u202Edriving\u202C \u2066x\u2069", "p", "Sec\u202Ation");
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        Assert.Equal("T", state.Plan!.Topic);
        Assert.Equal(["obj"], state.Plan.Objectives);
        Assert.Equal(["gannet driving x"], state.Plan.Queries.Select(q => q.Query));
        Assert.Equal(["Section"], state.Plan.Outline);
    }

    [Fact]
    public async Task Duplicate_queries_are_removed_before_the_budget_cut()
    {
        using var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""
            {"topic":"T","objectives":["o"],
             "queries":[{"query":"Gannet Diving","purpose":"p"},{"query":"gannet\ndiving","purpose":"p"},{"query":"GANNET DIVING ","purpose":"p"},{"query":"b","purpose":"p"},{"query":"c","purpose":"p"}],
             "outline":["A"]}
            """);
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial);

        // MaxSearches is 3: the three copies count once, so b and c both fit.
        Assert.Equal(["Gannet Diving", "b", "c"], state.Plan!.Queries.Select(q => q.Query));
    }

    [Fact]
    public async Task The_scripted_world_puts_the_sentinel_in_every_snippet_and_page()
    {
        using var h = new Harness();
        var hits = await h.Search.SearchAsync("gannet diving", 5, CancellationToken.None);
        Assert.All(hits, hit => Assert.Contains(ScriptedResearch.PageSentinel, hit.Snippet, StringComparison.Ordinal));
        var page = await h.Reader.ReadAsync(hits[0].Url, 8000, CancellationToken.None);
        Assert.StartsWith(ScriptedResearch.PageSentinel, page.Markdown, StringComparison.Ordinal);
        Assert.Contains($". {ScriptedResearch.PageSentinel} ", page.Markdown, StringComparison.Ordinal);
        // Even a page cut very short keeps it.
        Assert.Contains(ScriptedResearch.PageSentinel, (await h.Reader.ReadAsync(hits[0].Url, 40, CancellationToken.None)).Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_search_func_gets_the_sentinel_in_its_snippets_too()
    {
        using var h = new Harness(search: _ => [new SearchHit("T", new Uri("https://x.example/"), "Plain snippet.")]);
        var hits = await h.Search.SearchAsync("anything", 5, CancellationToken.None);
        Assert.All(hits, hit => Assert.Contains(ScriptedResearch.PageSentinel, hit.Snippet, StringComparison.Ordinal));
        Assert.StartsWith("Plain snippet.", hits[0].Snippet, StringComparison.Ordinal);
    }
}
