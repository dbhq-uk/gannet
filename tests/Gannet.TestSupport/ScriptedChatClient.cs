using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Gannet.TestSupport;

/// <summary>
/// An IChatClient that answers from a script, so workflow tests are deterministic and need no model. It never opens a
/// connection: every answer comes from the delegate the test gives it.
/// </summary>
public sealed partial class ScriptedChatClient : IChatClient
{
    private readonly Func<IReadOnlyList<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> respond;
    private readonly object gate = new();

    public ScriptedChatClient(Func<IReadOnlyList<ChatMessage>, ChatOptions?, ChatResponse> respond)
        : this((messages, options, _) => Task.FromResult(respond(messages, options)))
    {
    }

    /// <summary>An answer that can wait, so a test can hold a run inside a step.</summary>
    public ScriptedChatClient(Func<IReadOnlyList<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> respond)
    {
        this.respond = respond;
    }

    /// <summary>
    /// When true, a call whose prompt names no known role throws instead of reaching the script. A prompt wording
    /// change that stops <see cref="RoleOf"/> matching then fails the test at once, instead of the script quietly
    /// taking its "unknown" branch. On by default; a test that deliberately uses a bare prompt sets it to false.
    /// </summary>
    public bool RequireKnownRole { get; init; } = true;

    /// <summary>
    /// When set, a streamed call is answered by this instead of by the response script, so a test can make a stream end
    /// with a chosen finish reason, end without one, or fail part-way. A call is still recorded and still needs a known role.
    /// </summary>
    public Func<IReadOnlyList<ChatMessage>, ChatOptions?, CancellationToken, IAsyncEnumerable<ChatResponseUpdate>>? Streamer { get; set; }

    /// <summary>Every call's messages, in order. Read it after the run, not while calls are in flight.</summary>
    public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

    [GeneratedRegex(@"You are gannet's (planner|searcher|extractor|gap checker|writer)\.")]
    private static partial Regex RolePattern();

    public static ChatResponse Text(string text, long input = 10, long output = 5, ChatFinishReason? finishReason = null) =>
        new(new ChatMessage(ChatRole.Assistant, text))
        {
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output },
            FinishReason = finishReason ?? ChatFinishReason.Stop,
        };

    public static ChatResponse ToolCall(string name, IDictionary<string, object?> arguments) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), name, arguments)]))
        {
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
            FinishReason = ChatFinishReason.ToolCalls,
        };

    /// <summary>The role named in the system message or in ChatOptions.Instructions, or "unknown".</summary>
    public static string RoleOf(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        var system = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text)) + "\n" + options?.Instructions;
        var match = RolePattern().Match(system);
        return match.Success ? match.Groups[1].Value : "unknown";
    }

    public static string UserText(IReadOnlyList<ChatMessage> messages) =>
        string.Join("\n", messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));

    public static int FunctionResults(IReadOnlyList<ChatMessage> messages) =>
        messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var list = Record(messages, options);
        return respond(list, options, cancellationToken);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var streamer = Streamer;
        if (streamer is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var list = Record(messages, options);
            await foreach (var update in streamer(list, options, cancellationToken).WithCancellation(cancellationToken))
            {
                yield return update;
            }

            yield break;
        }

        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    private List<ChatMessage> Record(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var list = messages.ToList();
        if (RequireKnownRole && RoleOf(list, options) == "unknown")
        {
            throw new InvalidOperationException("The scripted model was called with a prompt that names no gannet role. Did a prompt's opening sentence change?");
        }

        lock (gate)
        {
            Calls.Add(list);
        }

        return list;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
