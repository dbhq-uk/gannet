using Gannet.Core.Events;

namespace Gannet.Research.Workflow;

/// <summary>
/// Writes one stage's chat to the run's events, for the Run page's columns. This is the only code that builds a
/// <see cref="ChatEntry"/> or <see cref="ChatEntryLive"/> (a test enforces it), because the two have the same shape
/// and picking the wrong one by hand would save page text.
/// Text holding page text or snippets goes out live in full (ChatEntryLive, never saved) and is saved only as its
/// redacted copy (ChatEntry), under the same entry ID, so a replay shows the chat without the pages.
/// </summary>
public sealed class ChatLog(Func<RunEvent, ValueTask> emit, ChatLane lane, string chat, string title)
{
    /// <summary>The standard redaction phrase: stands where page text or a snippet was, in the saved copy.</summary>
    public const string NotKept = "(page text not kept)";
    private int next;

    public string Chat => chat;

    /// <summary>Saved as it is. Pass only gannet's own prompt text, never search or reader result text.</summary>
    public ValueTask InstructionsAsync(string text) => SavedAsync(ChatEntryKind.Instructions, text);

    /// <summary>Saved as it is. Pass only gannet's own words, never search or reader result text: use <see cref="InputWithResultTextAsync"/> for that.</summary>
    public ValueTask InputAsync(string text) => SavedAsync(ChatEntryKind.Input, text);

    /// <summary>Saved as it is. Pass only the model's own words, never search or reader result text.</summary>
    public ValueTask ReplyAsync(string text) => SavedAsync(ChatEntryKind.Reply, text);

    /// <summary>Gannet's own words about what happened (a dropped section, a cut-off), saved as it is under the kind Note, never as the model's Reply. Pass nothing from the model, a page or a server.</summary>
    public ValueTask NoteAsync(string text) => SavedAsync(ChatEntryKind.Note, text);

    /// <summary>Saved as it is. Pass only the model's call (tool name and arguments), never a result.</summary>
    public ValueTask ToolCallAsync(string text) => SavedAsync(ChatEntryKind.ToolCall, text);

    /// <summary>A tool result in gannet's own words (an error, a spent budget): safe to save as it is. Never pass search or reader result text: use <see cref="ToolResultWithResultTextAsync"/> for that.</summary>
    public ValueTask ToolResultAsync(string text) => SavedAsync(ChatEntryKind.ToolResult, text);

    /// <summary>An input holding page text or snippets: the full text live, the redacted copy saved. The redacted copy is required and must differ from the full text.</summary>
    public ValueTask InputWithResultTextAsync(string full, string redacted) => TwinAsync(ChatEntryKind.Input, full, redacted);

    /// <summary>A tool result holding page text or snippets: the full text live, the redacted copy saved. The redacted copy is required and must differ from the full text.</summary>
    public ValueTask ToolResultWithResultTextAsync(string full, string redacted) => TwinAsync(ChatEntryKind.ToolResult, full, redacted);

    /// <summary>A reply that may quote page text: the full text live, the redacted copy saved. The redacted copy is required and must differ from the full text. The redacted copy is the saved version of the model's own reply, so it keeps <see cref="ChatEntryKind.Reply"/>; only gannet's own lines are <see cref="ChatEntryKind.Note"/>.</summary>
    public ValueTask ReplyWithResultTextAsync(string full, string redacted) => TwinAsync(ChatEntryKind.Reply, full, redacted);

    private ValueTask SavedAsync(ChatEntryKind kind, string text) => emit(new ChatEntry(NextId(), lane, chat, title, kind, text));

    private async ValueTask TwinAsync(ChatEntryKind kind, string full, string redacted)
    {
        // Checked before anything is emitted, so a mistake can never leave the full text as the only saved copy.
        if (string.IsNullOrWhiteSpace(redacted))
        {
            throw new ArgumentException($"A redacted copy is required; use \"{NotKept}\" where the page text was.", nameof(redacted));
        }

        if (string.Equals(full, redacted, StringComparison.Ordinal))
        {
            throw new ArgumentException("The redacted copy must not be the full text.", nameof(redacted));
        }

        var id = NextId();
        await emit(new ChatEntryLive(id, lane, chat, title, kind, full));
        await emit(new ChatEntry(id, lane, chat, title, kind, redacted));
    }

    private string NextId() => $"{chat}#{Interlocked.Increment(ref next)}";
}
