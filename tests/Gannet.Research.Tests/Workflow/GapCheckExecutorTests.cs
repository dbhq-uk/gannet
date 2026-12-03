using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class GapCheckExecutorTests
{
    private static ResearchState Ready(Harness h, int round = 0, int usableSources = 2, params string[] searches)
    {
        var sources = Enumerable.Range(1, 3).Select(n => new Source(new SourceId(n), new Uri($"https://s{n}.example/"), $"S{n}", "fake", "q", 0)
        {
            Included = true,
            PageRead = true,
            ExtractedFromPage = true,
            Extracted = true,
            Score = new SourceScore(55, CredibilityLevel.Medium, []),
        }).ToList();
        return h.Initial with
        {
            Plan = new ResearchPlan("T", ["O"], [new PlannedQuery("gannet diving", "p")], ["A"]),
            Sources = sources,
            Findings = [.. Enumerable.Range(1, usableSources).Select(n => new Finding(new SourceId(n), $"Fact {n}."))],
            SearchesRun = searches.Length == 0 ? ["gannet diving"] : searches,
            Round = round,
        };
    }

    private static Func<IReadOnlyList<ChatMessage>, ChatResponse> FollowUps(params string[] queries) =>
        _ => ScriptedChatClient.Text(System.Text.Json.JsonSerializer.Serialize(new
        {
            gaps = new[] { "A gap" },
            followUpQueries = queries.Select(q => new { query = q, purpose = "p" }).ToArray(),
        }));

    private static Func<IReadOnlyList<ChatMessage>, ChatResponse> Gaps(params string[] gaps) =>
        _ => ScriptedChatClient.Text(System.Text.Json.JsonSerializer.Serialize(new
        {
            gaps,
            followUpQueries = new[] { new { query = "gannet fresh", purpose = "p" } },
        }));

    [Fact]
    public async Task Gaps_in_round_zero_loop_back_with_follow_up_searches()
    {
        using var h = new Harness(rounds: 1);
        var (state, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        Assert.True(state.SearchAgain);
        Assert.Equal(1, state.Round);
        Assert.Equal(["gannet nesting sites"], state.PendingQueries.Select(q => q.Query));
        Assert.Contains(events, e => e is GapChecked { SearchingAgain: true });
        Assert.Contains(events, e => e is ChatEntry { Lane: ChatLane.Plan, Chat: "gap-0", Kind: ChatEntryKind.Reply });
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Rounds_spent_means_no_model_call_and_no_loop()
    {
        using var h = new Harness(rounds: 1);
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, round: 1));
        Assert.False(state.SearchAgain);
        Assert.Empty(state.PendingQueries);
        Assert.Empty(h.Model.Calls);
    }

    [Fact]
    public async Task Zero_rounds_never_asks_the_model()
    {
        using var h = new Harness(rounds: 0);
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));
        Assert.False(state.SearchAgain);
        Assert.Empty(h.Model.Calls);
    }

    [Fact]
    public async Task Searches_already_run_are_not_repeated()
    {
        using var h = new Harness(rounds: 1);
        var (state, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, searches: ["Gannet nesting sites"]));
        Assert.False(state.SearchAgain);
        Assert.Empty(state.PendingQueries);
        Assert.Contains(events, e => e is GapChecked { SearchingAgain: false });
    }

    [Fact]
    public async Task A_search_already_run_is_matched_ignoring_case_and_spacing()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps("  GANNET\n  diving ", "gannet fresh");
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));
        Assert.Equal(["gannet fresh"], state.PendingQueries.Select(q => q.Query));
    }

    [Fact]
    public async Task Fewer_than_two_usable_sources_stops_the_run()
    {
        using var h = new Harness(rounds: 0);
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, usableSources: 1)));
        Assert.Equal("gap-check", error.Step);
        Assert.Contains("at least 2 are needed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_guard_also_applies_when_rounds_are_spent_and_when_a_source_is_excluded()
    {
        using var h = new Harness(rounds: 1);
        var state = Ready(h, round: 1);
        state = state with { Sources = [.. state.Sources.Select(s => s.Id.Number == 2 ? s with { Included = false } : s)] };
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new GapCheckExecutor(h.Context), state));
        Assert.Equal("gap-check", error.Step);
    }

    [Fact]
    public async Task Rounds_spent_with_enough_findings_ends_normally()
    {
        using var h = new Harness(rounds: 1);
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, round: 1, usableSources: 3) with { SearchAgain = true });
        Assert.False(state.SearchAgain);
    }

    [Fact]
    public async Task Gaps_without_follow_ups_end_the_search_and_pass_the_guard()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps();
        var (state, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));
        Assert.False(state.SearchAgain);
        Assert.Equal(0, state.Round);
        Assert.Contains(events, e => e is GapChecked { SearchingAgain: false });
    }

    [Fact]
    public async Task A_follow_up_is_one_line_of_at_most_200_characters_and_empty_ones_are_dropped()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps("First\r\nsecond " + new string('q', 400), "   ", "‮\n");
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        var query = Assert.Single(state.PendingQueries).Query;
        Assert.Equal(200, query.Length);
        Assert.StartsWith("First second ", query, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', query);
    }

    [Fact]
    public async Task Follow_ups_that_repeat_each_other_are_kept_once()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps("gannet fresh", "Gannet  FRESH", "gannet other");
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));
        Assert.Equal(["gannet fresh", "gannet other"], state.PendingQueries.Select(q => q.Query));
    }

    [Fact]
    public async Task Follow_ups_are_cut_to_the_search_budget()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps("a", "b", "c", "d", "e");
        var (state, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        Assert.Equal(["a", "b", "c"], state.PendingQueries.Select(q => q.Query));   // MaxSearches = 3 in the harness
        Assert.Equal(3, events.OfType<GapChecked>().Single().FollowUps.Count);
    }

    [Fact]
    public async Task Each_model_call_gives_its_own_usage_event_and_state_usage_matches()
    {
        using var h = new Harness(rounds: 1);
        var answers = new Queue<ChatResponse>([
            ScriptedChatClient.Text("not json", 11, 3),
            ScriptedChatClient.Text("""{"gaps":["g"],"followUpQueries":[{"query":"gannet fresh","purpose":"p"}]}""", 20, 8),
        ]);
        h.Overrides["gap checker"] = _ => answers.Dequeue();
        var start = Ready(h) with { Usage = new UsageTotals(4, 100, 50) };

        var (state, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), start);

        var usage = events.OfType<ModelUsage>().ToList();
        Assert.Equal([(11L, 3L), (20L, 8L)], usage.Select(u => (u.InputTokens, u.OutputTokens)));
        Assert.All(usage, u => Assert.Equal("gap-check", u.Step));
        Assert.Equal(new UsageTotals(6, 131, 61), state.Usage);
    }

    [Fact]
    public async Task A_repair_call_that_throws_leaves_the_first_calls_usage_recorded()
    {
        using var h = new Harness(rounds: 1);
        var calls = 0;
        h.Overrides["gap checker"] = _ => ++calls == 1
            ? ScriptedChatClient.Text("not json", 25, 6)
            : throw new ServiceFailedException("model", "The model service failed.");

        await Assert.ThrowsAsync<ServiceFailedException>(() => h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h)));

        var usage = Assert.Single(h.AllEvents.OfType<ModelUsage>());
        Assert.Equal((25L, 6L, 1), (usage.InputTokens, usage.OutputTokens, usage.Calls));
    }

    [Fact]
    public async Task The_chat_saves_instructions_input_and_reply_in_the_plan_column()
    {
        using var h = new Harness(rounds: 1);
        var (_, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        var chat = events.OfType<ChatEntry>().Where(c => c.Lane == ChatLane.Plan && c.Chat == "gap-0").ToList();
        Assert.Equal([ChatEntryKind.Instructions, ChatEntryKind.Input, ChatEntryKind.Reply], chat.Select(c => c.Kind));
        Assert.All(chat, c => Assert.Equal("Gap check", c.ChatTitle));
        Assert.Contains("Fact 1.", chat[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_later_round_has_its_own_chat_and_title()
    {
        using var h = new Harness(rounds: 2);
        var (_, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, round: 1));

        var entry = events.OfType<ChatEntry>().First(c => c.Lane == ChatLane.Plan);
        Assert.Equal("gap-1", entry.Chat);
        Assert.Equal("Gap check, round 1", entry.ChatTitle);
    }

    [Fact]
    public async Task The_prompt_lists_the_searches_run_and_the_findings()
    {
        using var h = new Harness(rounds: 1);
        await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        var user = ScriptedChatClient.UserText(Assert.Single(h.Model.Calls));
        Assert.Contains("- gannet diving", user, StringComparison.Ordinal);
        Assert.Contains("[S1] S1", user, StringComparison.Ordinal);
        Assert.Contains("Fact 2.", user, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gaps_are_one_line_of_at_most_300_characters_empty_ones_are_dropped_and_ten_are_kept()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = Gaps(["a\r\nb", "  ", new string('g', 400), .. Enumerable.Range(1, 12).Select(n => $"gap {n}")]);
        var (_, events) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        var gaps = events.OfType<GapChecked>().Single().Gaps;
        Assert.Equal(10, gaps.Count);
        Assert.Equal("a b", gaps[0]);
        Assert.Equal(300, gaps[1].Length);
        Assert.Equal("gap 1", gaps[2]);
        Assert.All(gaps, g =>
        {
            Assert.DoesNotContain('\n', g);
            Assert.DoesNotContain('\r', g);
            Assert.InRange(g.Length, 1, 300);
        });
    }

    [Fact]
    public async Task A_follow_up_purpose_is_one_line_of_at_most_200_characters()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = _ => ScriptedChatClient.Text(System.Text.Json.JsonSerializer.Serialize(new
        {
            gaps = new[] { "g" },
            followUpQueries = new[] { new { query = "gannet fresh", purpose = "Why\r\nnow " + new string('p', 400) } },
        }));
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h));

        var purpose = Assert.Single(state.PendingQueries).Purpose;
        Assert.Equal(200, purpose.Length);
        Assert.StartsWith("Why now ", purpose, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_of_a_source_whose_page_was_not_read_do_not_make_it_usable()
    {
        // A run saved by 1.0.0 can hold findings that came from a search snippet; they do not count.
        using var h = new Harness(rounds: 0);
        var ready = Ready(h);
        ready = ready with { Sources = [ready.Sources[0], ready.Sources[1] with { ExtractedFromPage = false }, ready.Sources[2]] };

        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new GapCheckExecutor(h.Context), ready));

        Assert.Contains("Only 1 usable source was found", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "No usable sources were found; at least 2 are needed.")]
    [InlineData(1, "Only 1 usable source was found; at least 2 are needed.")]
    public async Task The_guard_says_source_or_sources_by_count(int usable, string expected)
    {
        using var h = new Harness(rounds: 0);
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h, usableSources: usable)));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_state_that_arrives_with_search_again_leaves_with_it_false_when_there_are_no_follow_ups()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps();
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h) with { SearchAgain = true });
        Assert.False(state.SearchAgain);
        Assert.Empty(state.PendingQueries);
    }

    [Fact]
    public async Task Follow_ups_are_not_repeated_from_the_pending_queries()
    {
        using var h = new Harness(rounds: 1);
        h.Overrides["gap checker"] = FollowUps("gannet  FRESH", "gannet other");
        var (state, _) = await h.RunStepAsync(new GapCheckExecutor(h.Context), Ready(h) with { PendingQueries = [new PlannedQuery("gannet fresh", "p")] });
        Assert.Equal(["gannet other"], state.PendingQueries.Select(q => q.Query));
    }
}
