using Gannet.Core.Events;
using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

public class ChatLogTests
{
    private static (ChatLog Chat, List<RunEvent> Events) Make(ChatLane lane = ChatLane.Read, string chat = "read-S1", string title = "S1 Diving")
    {
        var events = new List<RunEvent>();
        return (new ChatLog(e => { events.Add(e); return ValueTask.CompletedTask; }, lane, chat, title), events);
    }

    [Fact]
    public async Task Result_text_goes_out_live_and_is_saved_only_redacted_under_one_id()
    {
        var (chat, events) = Make();

        await chat.InstructionsAsync("You are gannet's extractor.");
        await chat.InputWithResultTextAsync("Source: Diving\n\nThe page text itself.", "Source: Diving\n\n" + ChatLog.NotKept);
        await chat.ReplyAsync("{\"findings\":[\"A fact.\"]}");

        Assert.Equal(["read-S1#1", "read-S1#2", "read-S1#2", "read-S1#3"], events.Select(e => e switch { ChatEntry c => c.EntryId, ChatEntryLive l => l.EntryId, _ => "" }));
        Assert.Contains("The page text itself.", Assert.Single(events.OfType<ChatEntryLive>()).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Text.Contains("The page text itself.", StringComparison.Ordinal));
        Assert.All(events.OfType<ChatEntry>(), c => Assert.Equal(ChatLane.Read, c.Lane));
    }

    [Fact]
    public async Task A_reply_twin_is_live_first_then_saved_redacted_under_one_id()
    {
        var (chat, events) = Make(ChatLane.Search, "search-0", "Search");

        await chat.ReplyWithResultTextAsync("The page says SECRET.", "Search finished.");

        var live = Assert.IsType<ChatEntryLive>(events[0]);
        var saved = Assert.IsType<ChatEntry>(events[1]);
        Assert.Equal(live.EntryId, saved.EntryId);
        Assert.Equal(ChatEntryKind.Reply, live.Kind);
        Assert.Equal(ChatEntryKind.Reply, saved.Kind);
        Assert.Equal("Search finished.", saved.Text);
        await Assert.ThrowsAsync<ArgumentException>(async () => await chat.ReplyWithResultTextAsync("same", "same"));
        await Assert.ThrowsAsync<ArgumentException>(async () => await chat.ReplyWithResultTextAsync("page text", " "));
    }

    [Fact]
    public void The_standard_redaction_phrase_is_page_text_not_kept()
    {
        Assert.Equal("(page text not kept)", ChatLog.NotKept);
    }

    [Fact]
    public async Task A_tool_result_twin_is_live_first_then_saved_with_the_same_kind_lane_and_chat()
    {
        var (chat, events) = Make(ChatLane.Search, "search-1", "Search round 1");

        await chat.ToolResultWithResultTextAsync("S1 Title\nsnippet text", "S1 Title\n" + ChatLog.NotKept);

        var live = Assert.IsType<ChatEntryLive>(events[0]);
        var saved = Assert.IsType<ChatEntry>(events[1]);
        Assert.Equal(live.EntryId, saved.EntryId);
        Assert.Equal(ChatEntryKind.ToolResult, live.Kind);
        Assert.Equal(ChatEntryKind.ToolResult, saved.Kind);
        Assert.Equal(ChatLane.Search, saved.Lane);
        Assert.Equal("search-1", saved.Chat);
        Assert.Equal("Search round 1", saved.ChatTitle);
        Assert.DoesNotContain("snippet text", saved.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_saved_method_writes_one_saved_entry_of_its_kind()
    {
        var (chat, events) = Make();

        await chat.InstructionsAsync("a");
        await chat.InputAsync("b");
        await chat.ReplyAsync("c");
        await chat.ToolCallAsync("d");
        await chat.ToolResultAsync("e");

        Assert.Empty(events.OfType<ChatEntryLive>());
        Assert.Equal(
            [ChatEntryKind.Instructions, ChatEntryKind.Input, ChatEntryKind.Reply, ChatEntryKind.ToolCall, ChatEntryKind.ToolResult],
            events.OfType<ChatEntry>().Select(c => c.Kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_redaction_is_refused_for_an_input_and_nothing_is_emitted(string redacted)
    {
        var (chat, events) = Make();

        await Assert.ThrowsAsync<ArgumentException>(async () => await chat.InputWithResultTextAsync("page text", redacted));
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_redaction_is_refused_for_a_tool_result_and_nothing_is_emitted(string redacted)
    {
        var (chat, events) = Make();

        await Assert.ThrowsAsync<ArgumentException>(async () => await chat.ToolResultWithResultTextAsync("page text", redacted));
        Assert.Empty(events);
    }

    [Fact]
    public async Task A_redaction_equal_to_the_full_text_is_refused()
    {
        var (chat, events) = Make();

        await Assert.ThrowsAsync<ArgumentException>(async () => await chat.ToolResultWithResultTextAsync("page text", "page text"));
        Assert.Empty(events);
    }

    [Fact]
    public async Task Entry_ids_are_unique_when_a_chat_is_written_from_many_tasks()
    {
        var (chat, events) = Make();
        var gate = new object();
        var log = new ChatLog(e => { lock (gate) { events.Add(e); } return ValueTask.CompletedTask; }, ChatLane.Read, "read-S9", "S9");

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(async () => await log.ReplyAsync("r" + i))));

        Assert.Equal(50, events.OfType<ChatEntry>().Select(c => c.EntryId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("read-S1", chat.Chat);
    }
}
