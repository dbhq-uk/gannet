using Gannet.Core.Domain;
using Gannet.Core.Events;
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
        var h = new Harness();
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
    public async Task Plan_is_cut_to_the_budget()
    {
        var h = new Harness();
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
        var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""");
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));
        Assert.Equal("plan", error.Step);
    }

    [Fact]
    public async Task A_state_that_already_has_a_plan_passes_through()
    {
        var h = new Harness();
        var planned = h.Initial with { Plan = new ResearchPlan("T", ["o"], [new PlannedQuery("q", "p")], ["A"]) };
        var (state, _) = await h.RunStepAsync(new PlanExecutor(h.Context), planned);
        Assert.Equal("T", state.Plan!.Topic);
        Assert.Empty(h.Model.Calls);
    }

    [Fact]
    public async Task A_section_title_is_one_line_of_at_most_120_characters()
    {
        var h = new Harness();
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
        var h = new Harness();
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
        var h = new Harness();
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
        var h = new Harness();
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
        var h = new Harness();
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
        var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("this is not json", input: 40, output: 7);

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));

        // Two attempts (the answer and one repair), so 80 and 14.
        Assert.Equal(80, error.InputTokens);
        Assert.Equal(14, error.OutputTokens);
        var usage = Assert.Single(h.AllEvents.OfType<ModelUsage>());
        Assert.Equal("plan", usage.Step);
        Assert.Equal(80, usage.InputTokens);
        Assert.Equal(14, usage.OutputTokens);
        Harness.AssertNoSentinelSaved(h.AllEvents);
    }

    [Fact]
    public async Task A_plan_with_no_queries_still_reports_its_tokens()
    {
        var h = new Harness();
        h.Overrides["planner"] = _ => ScriptedChatClient.Text("""{"topic":"T","objectives":["o"],"queries":[],"outline":["A"]}""", input: 30, output: 9);

        await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new PlanExecutor(h.Context), h.Initial));

        var usage = Assert.Single(h.AllEvents.OfType<ModelUsage>());
        Assert.Equal((30, 9), (usage.InputTokens, usage.OutputTokens));
    }

    [Fact]
    public void The_sentinel_check_catches_page_text_in_a_saved_event_and_in_the_state()
    {
        // A positive control: the check must fail when the sentinel is there, or a pass proves nothing.
        var chat = new ChatEntry("e#1", ChatLane.Read, "read", "Reader", ChatEntryKind.Input, "Text " + ScriptedResearch.PageSentinel);
        Assert.ThrowsAny<Exception>(() => Harness.AssertNoSentinelSaved([chat]));

        var h = new Harness();
        var state = h.Initial with { Findings = [new Finding(new SourceId(1), ScriptedResearch.PageSentinel)] };
        Assert.ThrowsAny<Exception>(() => Harness.AssertNoSentinelSaved([], state));

        // Transient events are never saved, so they may carry it.
        var live = new ChatEntryLive("e#1", ChatLane.Read, "read", "Reader", ChatEntryKind.Input, "Text " + ScriptedResearch.PageSentinel);
        Harness.AssertNoSentinelSaved([live]);
    }

    [Fact]
    public async Task The_scripted_world_puts_the_sentinel_in_every_snippet_and_page()
    {
        var h = new Harness();
        var hits = await h.Search.SearchAsync("gannet diving", 5, CancellationToken.None);
        Assert.All(hits, hit => Assert.Contains(ScriptedResearch.PageSentinel, hit.Snippet, StringComparison.Ordinal));
        var page = await h.Reader.ReadAsync(hits[0].Url, 8000, CancellationToken.None);
        Assert.Contains(ScriptedResearch.PageSentinel, page.Markdown, StringComparison.Ordinal);
    }
}
