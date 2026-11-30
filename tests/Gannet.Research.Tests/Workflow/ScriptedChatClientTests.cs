using Gannet.TestSupport;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class ScriptedChatClientTests
{
    [Theory]
    [InlineData("planner")]
    [InlineData("searcher")]
    [InlineData("extractor")]
    [InlineData("gap checker")]
    [InlineData("writer")]
    public void RoleOf_reads_the_role_from_a_system_message(string role)
    {
        List<ChatMessage> messages = [new(ChatRole.System, $"You are gannet's {role}. More."), new(ChatRole.User, "hi")];
        Assert.Equal(role, ScriptedChatClient.RoleOf(messages, null));
    }

    [Fact]
    public void RoleOf_reads_the_role_from_chat_options_instructions()
    {
        List<ChatMessage> messages = [new(ChatRole.User, "hi")];
        Assert.Equal("searcher", ScriptedChatClient.RoleOf(messages, new ChatOptions { Instructions = "You are gannet's searcher. Go." }));
    }

    [Fact]
    public void RoleOf_says_unknown_for_other_text()
    {
        List<ChatMessage> messages = [new(ChatRole.System, "You are a helpful bot."), new(ChatRole.User, "hi")];
        Assert.Equal("unknown", ScriptedChatClient.RoleOf(messages, null));
    }

    [Fact]
    public async Task A_client_refuses_a_prompt_with_no_known_role_unless_told_otherwise()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("x"));
        Assert.True(client.RequireKnownRole);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Empty(client.Calls);

        var ok = await client.GetResponseAsync([new ChatMessage(ChatRole.System, "You are gannet's writer."), new ChatMessage(ChatRole.User, "hi")]);
        Assert.Equal("x", ok.Text);
    }

    [Fact]
    public async Task A_client_set_to_accept_any_prompt_answers_a_bare_one()
    {
        var client = new ScriptedChatClient((_, _) => ScriptedChatClient.Text("x")) { RequireKnownRole = false };

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal("x", response.Text);
    }

    [Fact]
    public async Task The_async_form_can_wait_and_calls_are_recorded()
    {
        var gate = new TaskCompletionSource();
        var client = new ScriptedChatClient(async (_, _, _) =>
        {
            await gate.Task;
            return ScriptedChatClient.Text("late");
        })
        { RequireKnownRole = false };

        var pending = client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        Assert.False(pending.IsCompleted);
        Assert.Single(client.Calls);
        gate.SetResult();
        Assert.Equal("late", (await pending).Text);
    }

    [Fact]
    public async Task Text_reports_usage_and_a_stop_by_default()
    {
        var response = ScriptedChatClient.Text("a", 7, 3);
        Assert.Equal((7, 3), (response.Usage!.InputTokenCount, response.Usage.OutputTokenCount));
        Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
        Assert.Equal(ChatFinishReason.Length, ScriptedChatClient.Text("a", finishReason: ChatFinishReason.Length).FinishReason);

        var client = new ScriptedChatClient((_, _) => response) { RequireKnownRole = false };
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
        {
            updates.Add(update);
        }

        Assert.Equal("a", string.Concat(updates.Select(u => u.Text)));
    }

    [Fact]
    public void ToolCall_builds_a_function_call_and_the_helpers_read_messages()
    {
        var call = ScriptedChatClient.ToolCall("search", new Dictionary<string, object?> { ["query"] = "q" });
        var function = Assert.IsType<FunctionCallContent>(Assert.Single(call.Messages[0].Contents));
        Assert.Equal("search", function.Name);

        List<ChatMessage> messages =
        [
            new(ChatRole.User, "first"),
            new(ChatRole.Tool, [new FunctionResultContent("1", "r")]),
            new(ChatRole.User, "second"),
        ];
        Assert.Equal("first\nsecond", ScriptedChatClient.UserText(messages));
        Assert.Equal(1, ScriptedChatClient.FunctionResults(messages));
    }
}
