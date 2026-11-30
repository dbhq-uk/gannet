using System.Text.Json;
using System.Text.Json.Serialization;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Services;
using Gannet.Research.Prompts;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class StructuredCallTests
{
    // A property name this long makes the parser's own error message longer than the 300-character cap.
    private const string LongName = "pppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppp";
    private static readonly Prompt PlanPrompt = new("You are gannet's planner.", "Q");

    private sealed record LongNamed([property: JsonPropertyName(LongName)] int Value);

    private const string Sentinel = "SENTINEL-PAGE-TEXT-7731";
    private static readonly Prompt Prompt = new("You are gannet's extractor.", "Source: T");

    private static ScriptedChatClient Answers(params string[] texts)
    {
        var queue = new Queue<string>(texts);
        return new ScriptedChatClient((_, _) => ScriptedChatClient.Text(queue.Dequeue()));
    }

    private static (ChatLog Chat, List<RunEvent> Events) NewChat()
    {
        var events = new List<RunEvent>();
        return (new ChatLog(e => { events.Add(e); return ValueTask.CompletedTask; }, ChatLane.Read, "read-S1", "S1"), events);
    }

    [Theory]
    [InlineData("""{"findings":["a","b"]}""")]
    [InlineData("```json\n{\"findings\":[\"a\",\"b\"]}\n```")]
    [InlineData("Here you go:\n{\"findings\": [\"a\", \"b\"]}\nHope that helps.")]
    public void Parse_accepts_bare_fenced_and_wrapped_json(string text)
    {
        Assert.Equal(["a", "b"], StructuredCall.Parse<FindingsResult>(text)!.Findings);
    }

    [Fact]
    public async Task Valid_answer_needs_one_call_and_reports_usage()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("""{"findings":["a"]}""", 100, 20));
        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);
        Assert.Equal(["a"], result.Value.Findings);
        Assert.Equal((100, 20), (result.InputTokens, result.OutputTokens));
        Assert.Single(client.Calls);
    }

    [Fact]
    public async Task Invalid_answer_gets_one_repair_attempt_with_the_error()
    {
        var client = Answers("not json at all", """{"findings":["fixed"]}""");

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal(["fixed"], result.Value.Findings);
        Assert.Equal(2, client.Calls.Count);
        Assert.Contains("not valid JSON", ScriptedChatClient.UserText(client.Calls[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_bad_answers_fail_the_step_without_quoting_the_model()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text($"still not json {Sentinel}"));
        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));
        Assert.Equal("extract", error.Step);
        Assert.Equal(2, client.Calls.Count);
        Assert.DoesNotContain(Sentinel, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("JSON object found", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_chat_gets_each_reply_and_the_repair_message()
    {
        var client = Answers("not json", """{"findings":["fixed"]}""");
        var (chat, events) = NewChat();

        await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None, chat);

        Assert.Equal(
            [ChatEntryKind.Reply, ChatEntryKind.Input, ChatEntryKind.Reply],
            events.OfType<ChatEntry>().Select(c => c.Kind));
    }

    [Fact]
    public async Task The_saved_reply_is_cleaned_and_keeps_its_line_breaks()
    {
        var client = Answers("Here:\n\u202E\u0000{\"findings\":[\"a\"]}\u200F\nDone");
        var (chat, events) = NewChat();

        await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None, chat);

        Assert.Equal("Here:\n{\"findings\":[\"a\"]}\nDone", Assert.Single(events.OfType<ChatEntry>()).Text);
    }

    [Fact]
    public async Task A_long_saved_reply_is_cut_and_says_so()
    {
        var long_ = """{"findings":["a"]}""" + new string(' ', ExecutorText.MaxSavedReplyCharacters) + "TAIL-OF-THE-REPLY";
        var client = Answers(long_);
        var (chat, events) = NewChat();

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None, chat);

        Assert.Equal(["a"], result.Value.Findings);   // the answer itself is read in full
        var saved = Assert.Single(events.OfType<ChatEntry>()).Text;
        Assert.EndsWith(" [reply cut at 4,000 characters]", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("TAIL-OF-THE-REPLY", saved, StringComparison.Ordinal);
        Assert.Equal(ExecutorText.MaxSavedReplyCharacters + " [reply cut at 4,000 characters]".Length, saved.Length);
        Assert.Empty(events.OfType<ChatEntryLive>());
    }

    [Fact]
    public async Task The_chat_never_gets_the_input_prompt()
    {
        var prompt = new Prompt("You are gannet's extractor.", $"Source text: {Sentinel}");
        var client = Answers("not json", """{"findings":["fixed"]}""");
        var (chat, events) = NewChat();

        await StructuredCall.GetAsync<FindingsResult>(client, prompt, "extract", CancellationToken.None, chat);

        Assert.NotEmpty(events);
        Assert.All(events.OfType<ChatEntry>(), e => Assert.DoesNotContain(Sentinel, e.Text, StringComparison.Ordinal));
        Assert.Empty(events.OfType<ChatEntryLive>());
        Assert.DoesNotContain(events.OfType<ChatEntry>(), e => e.Kind == ChatEntryKind.Instructions);
    }

    [Fact]
    public async Task Usage_is_reported_after_each_completed_call()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope", 7, 2), ScriptedChatClient.Text("""{"findings":["ok"]}""", 9, 4)]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());
        var seen = new List<(long, long)>();

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None, onUsage: (i, o) =>
        {
            seen.Add((i, o));
            return ValueTask.CompletedTask;
        });

        Assert.Equal([(7L, 2L), (9L, 4L)], seen);
        Assert.Equal(16, result.InputTokens);
    }

    [Fact]
    public async Task Usage_is_reported_for_a_call_that_ends_the_step_and_for_the_call_before_a_throwing_repair()
    {
        var cutOff = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("{", 30, 4, ChatFinishReason.Length));
        var seen = new List<(long, long)>();
        ValueTask Record(long i, long o)
        {
            seen.Add((i, o));
            return ValueTask.CompletedTask;
        }

        await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(cutOff, Prompt, "extract", CancellationToken.None, onUsage: Record));
        Assert.Equal([(30L, 4L)], seen);

        seen.Clear();
        var calls = 0;
        var throwing = new ScriptedChatClient((_, _) => ++calls == 1 ? ScriptedChatClient.Text("nope", 12, 3) : throw new InvalidOperationException("boom"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => StructuredCall.GetAsync<FindingsResult>(throwing, Prompt, "extract", CancellationToken.None, onUsage: Record));
        Assert.Equal([(12L, 3L)], seen);
    }

    [Fact]
    public async Task A_cut_off_answer_fails_at_once_with_no_repair()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("""{"findings":["a""", finishReason: ChatFinishReason.Length));
        var (chat, events) = NewChat();

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None, chat));

        Assert.Equal("extract", error.Step);
        Assert.Equal("The extract step's model answer was cut off at its output limit.", error.Message);
        Assert.Single(client.Calls);
        Assert.Equal([ChatEntryKind.Reply], events.OfType<ChatEntry>().Select(c => c.Kind));
    }

    [Fact]
    public async Task A_cut_off_repair_answer_also_fails()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope"), ScriptedChatClient.Text("""{"findings":["a""", finishReason: ChatFinishReason.Length)]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Equal("The extract step's model answer was cut off at its output limit.", error.Message);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task A_filtered_answer_fails_at_once_with_no_repair()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text(string.Empty, 30, 4, ChatFinishReason.ContentFilter));

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "plan", CancellationToken.None));

        Assert.Equal("plan", error.Step);
        Assert.Equal("The plan step's model answer was stopped by the provider, which reported a content filter or a reason gannet does not recognise.", error.Message);
        Assert.Single(client.Calls);
        Assert.Equal((30, 4), (error.InputTokens, error.OutputTokens));
    }

    [Fact]
    public async Task A_provider_that_sets_no_finish_reason_is_normal()
    {
        var response = ScriptedChatClient.Text("""{"findings":["a"]}""");
        response.FinishReason = null;
        var client = new ScriptedChatClient((_, _) => response);

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal(["a"], result.Value.Findings);
    }

    [Fact]
    public async Task A_missing_field_gets_a_repair_that_names_it()
    {
        var client = Answers("{}", """{"findings":["fixed"]}""");

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal(["fixed"], result.Value.Findings);
        var repair = ScriptedChatClient.UserText(client.Calls[1]);
        Assert.Contains("findings", repair, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", repair, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_null_inside_a_list_gets_a_repair_that_names_it()
    {
        var client = Answers("""{"findings":["a",null]}""", """{"findings":["a","b"]}""");

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal(["a", "b"], result.Value.Findings);
        Assert.Contains("findings[1]", ScriptedChatClient.UserText(client.Calls[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_field_inside_a_list_element_is_found()
    {
        const string Bad = """{"topic":"t","objectives":[],"queries":[{"query":"q"}],"outline":[]}""";
        const string Good = """{"topic":"t","objectives":["o"],"queries":[{"query":"q","purpose":"p"}],"outline":["s"]}""";
        var client = Answers(Bad, Good);

        var result = await StructuredCall.GetAsync<PlanResult>(client, new Prompt("You are gannet's planner.", "Q"), "plan", CancellationToken.None);

        Assert.Equal("p", result.Value.Queries[0].Purpose);
        Assert.Contains("queries[0].purpose", ScriptedChatClient.UserText(client.Calls[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shape_that_stays_wrong_fails_the_step()
    {
        var client = Answers("{}", """{"findings":null}""");

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Equal("extract", error.Step);
    }

    [Fact]
    public async Task Empty_lists_and_empty_strings_are_valid()
    {
        var client = Answers("""{"topic":"","objectives":[],"queries":[],"outline":[]}""");

        var result = await StructuredCall.GetAsync<PlanResult>(client, new Prompt("You are gannet's planner.", "Q"), "plan", CancellationToken.None);

        Assert.Empty(result.Value.Queries);
        Assert.Single(client.Calls);
    }

    [Fact]
    public void The_parser_error_is_cut_to_300_characters()
    {
        Assert.Equal(300, StructuredCall.CutParserError(new string('x', 1000)).Length);
        Assert.Equal("short", StructuredCall.CutParserError("short"));
    }

    [Fact]
    public async Task Missing_usage_counts_as_zero_and_repair_tokens_are_added()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope", 100, 20), new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"findings":["a"]}"""))]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal((100, 20), (result.InputTokens, result.OutputTokens));
    }

    [Fact]
    public async Task Repair_tokens_are_added_to_the_first_attempts()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope", 100, 20), ScriptedChatClient.Text("""{"findings":["a"]}""", 50, 7)]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());

        var result = await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal((150, 27), (result.InputTokens, result.OutputTokens));
    }

    [Fact]
    public async Task The_call_sends_the_system_part_then_the_user_part_and_asks_for_a_json_schema()
    {
        ChatOptions? seen = null;
        var client = new ScriptedChatClient((_, options) =>
        {
            seen = options;
            return ScriptedChatClient.Text("""{"findings":["a"]}""");
        });

        await StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None);

        Assert.Equal([ChatRole.System, ChatRole.User], client.Calls[0].Select(m => m.Role));
        Assert.Equal("You are gannet's extractor.", client.Calls[0][0].Text);
        Assert.Equal("Source: T", client.Calls[0][1].Text);
        var format = Assert.IsType<ChatResponseFormatJson>(seen!.ResponseFormat);
        Assert.NotNull(format.Schema);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var client = Answers("""{"findings":["a"]}""");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", cts.Token));
    }

    [Fact]
    public async Task A_cut_off_answer_reports_the_tokens_spent()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("""{"findings":["a""", 100, 20, ChatFinishReason.Length));

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Equal((100, 20), (error.InputTokens, error.OutputTokens));
    }

    [Fact]
    public async Task A_failed_repair_reports_the_tokens_of_both_attempts()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope", 100, 20), ScriptedChatClient.Text("still nope", 50, 7)]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Equal((150, 27), (error.InputTokens, error.OutputTokens));
    }

    [Fact]
    public async Task A_cut_off_repair_answer_reports_the_tokens_of_both_attempts()
    {
        var answers = new Queue<ChatResponse>([ScriptedChatClient.Text("nope", 100, 20), ScriptedChatClient.Text("""{"findings":["a""", 50, 7, ChatFinishReason.Length)]);
        var client = new ScriptedChatClient((_, _) => answers.Dequeue());

        var error = await Assert.ThrowsAsync<ModelOutputException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Equal((150, 27), (error.InputTokens, error.OutputTokens));
    }

    [Fact]
    public async Task A_service_error_from_the_model_passes_through_untouched()
    {
        var thrown = new RateLimitedException("model", TimeSpan.FromSeconds(3), "The model is rate limited.");
        var client = new ScriptedChatClient((_, _) => throw thrown);

        var caught = await Assert.ThrowsAsync<RateLimitedException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Same(thrown, caught);
    }

    [Fact]
    public async Task A_service_error_from_the_repair_call_passes_through_untouched()
    {
        var thrown = new QuotaExhaustedException("model", "The model's quota is used up.");
        var calls = 0;
        var client = new ScriptedChatClient((_, _) => ++calls == 1 ? ScriptedChatClient.Text("nope") : throw thrown);

        var caught = await Assert.ThrowsAsync<QuotaExhaustedException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", CancellationToken.None));

        Assert.Same(thrown, caught);
    }

    [Fact]
    public async Task Cancellation_during_the_model_call_passes_through()
    {
        using var cts = new CancellationTokenSource();
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return ScriptedChatClient.Text("""{"findings":["a"]}""");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", cts.Token));
        Assert.Single(client.Calls);
    }

    [Fact]
    public async Task Cancellation_during_the_repair_call_passes_through()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            if (++calls == 1)
            {
                return ScriptedChatClient.Text("nope");
            }

            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return ScriptedChatClient.Text("""{"findings":["a"]}""");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StructuredCall.GetAsync<FindingsResult>(client, Prompt, "extract", cts.Token));
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task A_long_parser_error_is_capped_at_300_characters_in_the_repair_message()
    {
        var bad = $$"""{"{{LongName}}":"x"}""";
        var parserMessage = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LongNamed>(bad, GannetJson.Options)).Message;
        Assert.True(parserMessage.Length > 300, "the test needs a parser message longer than the cap");
        var client = Answers(bad, $$"""{"{{LongName}}":1}""");

        var result = await StructuredCall.GetAsync<LongNamed>(client, PlanPrompt, "plan", CancellationToken.None);

        Assert.Equal(1, result.Value.Value);
        var repair = client.Calls[1][^1].Text;
        const string Before = "That reply was not valid JSON for the requested shape (";
        const string After = "). Reply with the JSON object only.";
        Assert.StartsWith(Before, repair, StringComparison.Ordinal);
        Assert.EndsWith(After, repair, StringComparison.Ordinal);
        Assert.Equal(300, repair.Length - Before.Length - After.Length);
    }
}
