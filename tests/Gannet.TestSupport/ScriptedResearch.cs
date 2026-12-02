using System.Text.RegularExpressions;
using Gannet.Core.Services;
using Microsoft.Extensions.AI;

namespace Gannet.TestSupport;

/// <summary>
/// A scripted world for tests: a planner that plans two searches, a search service with fixed results, a reader
/// that always works, an extractor that returns one finding per source, a gap checker that asks for one follow-up
/// search the first time, and a writer that cites S1, S2 and one ID that does not exist.
/// </summary>
public sealed partial class ScriptedResearch
{
    /// <summary>
    /// Appears in every page and every search snippet this world returns. A test that finds it in a saved event or a
    /// saved state has found page text on its way to disk (AGENTS.md rule 2).
    /// </summary>
    public const string PageSentinel = "SENTINEL-PAGE-TEXT-7f3a";

    public const string PlanJson = """
        {"topic":"Gannets","objectives":["How gannets dive","Where gannets nest"],
         "queries":[{"query":"gannet diving","purpose":"diving"},{"query":"gannet colonies","purpose":"nesting"}],
         "outline":["Diving","Colonies"]}
        """;

    public static readonly string SectionText =
        "Northern gannets dive into the sea from heights of up to thirty metres and fold their wings just before they hit the water [S1]. " +
        "They nest in large, noisy colonies on cliffs and rocky islands around the North Atlantic, returning to the same site each year [S2]. " +
        "Air sacs in the face and chest cushion the impact of each dive, which is why the birds can fish this way all day [S1]. " +
        "A claim with an invented source should not survive [S99].";

    private int gapCalls;

    [GeneratedRegex(@"Source: (?<title>.+?) \(")]
    private static partial Regex SourceTitle();

    public ScriptedResearch(Func<string, IReadOnlyList<SearchHit>>? search = null)
    {
        var source = search ?? DefaultSearch;
        // Every snippet carries the sentinel, even one a test's own search func made.
        Search = new FakeSearchProvider("fake", q => [.. source(q).Select(h => h.Snippet.Contains(PageSentinel, StringComparison.Ordinal) ? h : h with { Snippet = $"{h.Snippet} {PageSentinel}" })]);
        // The sentinel is at the start, so a reader cut to a few characters still holds it, and again after the first sentence.
        Reader = new FakePageReader("builtin", u => new PageContent(u, "Page", $"{PageSentinel} Text of {u}. {PageSentinel} " + new string('x', 200), "builtin"));
        Model = new ScriptedChatClient(RespondAsync);
    }

    public FakeSearchProvider Search { get; }

    public FakePageReader Reader { get; }

    public ScriptedChatClient Model { get; }

    /// <summary>Completes the first time the extractor is asked for a reply, so a test can wait for the run to reach the extract step without sleeping.</summary>
    public TaskCompletionSource ExtractStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes the first time the planner is asked for a reply.</summary>
    public TaskCompletionSource PlannerStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, the planner waits for it, so a test can stop a run inside the plan step.</summary>
    public TaskCompletionSource? PlannerGate { get; set; }

    /// <summary>When set, the extractor waits for it, so a test can stop a run inside the extract step.</summary>
    public TaskCompletionSource? ExtractGate { get; set; }

    /// <summary>Overrides one role's answer; the others keep their default script.</summary>
    public Dictionary<string, Func<IReadOnlyList<ChatMessage>, ChatResponse>> Overrides { get; } = [];

    public static IReadOnlyList<SearchHit> DefaultSearch(string query) => query switch
    {
        "gannet diving" => [Hit("https://a.example/dive", "Diving"), Hit("https://b.example/dive2", "Plunge")],
        "gannet colonies" => [Hit("https://c.example/colony", "Colonies"), Hit("https://a.example/dive", "Diving")],
        "gannet nesting sites" => [Hit("https://d.example/nest", "Nesting")],
        _ => [],
    };

    public static SearchHit Hit(string url, string title) => new(title, new Uri(url), $"Snippet for {title}. {PageSentinel}");

    private async Task<ChatResponse> RespondAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var role = ScriptedChatClient.RoleOf(messages, options);
        if (role == "planner")
        {
            PlannerStarted.TrySetResult();
            if (PlannerGate is not null)
            {
                await PlannerGate.Task.WaitAsync(ct);
            }
        }

        if (role == "extractor")
        {
            ExtractStarted.TrySetResult();
            if (ExtractGate is not null)
            {
                await ExtractGate.Task.WaitAsync(ct);
            }
        }

        if (Overrides.TryGetValue(role, out var custom))
        {
            return custom(messages);
        }

        return role switch
        {
            "planner" => ScriptedChatClient.Text(PlanJson),
            "searcher" => ScriptedChatClient.FunctionResults(messages) switch
            {
                0 => ScriptedChatClient.ToolCall("search", new Dictionary<string, object?> { ["query"] = "gannet diving", ["reason"] = "start with the main topic" }),
                1 => ScriptedChatClient.ToolCall("read_page", new Dictionary<string, object?> { ["sourceId"] = "S1" }),
                2 => ScriptedChatClient.ToolCall("read_page", new Dictionary<string, object?> { ["sourceId"] = "S2" }),
                _ => ScriptedChatClient.Text("Found how gannets dive."),
            },
            "extractor" => ScriptedChatClient.Text($$"""{"findings":["Finding from {{SourceTitle().Match(ScriptedChatClient.UserText(messages)).Groups["title"].Value}}."]}"""),
            "gap checker" => Interlocked.Increment(ref gapCalls) == 1
                ? ScriptedChatClient.Text("""{"gaps":["Nesting sites"],"followUpQueries":[{"query":"gannet nesting sites","purpose":"nesting"}]}""")
                : ScriptedChatClient.Text("""{"gaps":[],"followUpQueries":[]}"""),
            "writer" => ScriptedChatClient.Text(SectionText),
            _ => throw new InvalidOperationException($"No script for role '{role}'."),
        };
    }
}
