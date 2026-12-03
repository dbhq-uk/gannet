using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Gannet.Core.Domain;
using Gannet.Core.Models;

namespace Gannet.Research.Workflow.Executors;

internal static partial class ExecutorText
{
    /// <summary>About three characters per token is a safe estimate for English prose.</summary>
    private const int CharactersPerToken = 3;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static string Bullets(IEnumerable<string> items)
    {
        var text = string.Join("\n", items.Select(i => "- " + i));
        return text.Length == 0 ? "- (none)" : text;
    }

    public static string Today(TimeProvider time) =>
        time.GetUtcNow().ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>How many characters of input fit in the model's context after reserving tokens for instructions and the answer.</summary>
    public static int CharactersFor(ModelHandle model, int reserveTokens) =>
        Math.Max(1000, (model.Capabilities.ContextWindow - reserveTokens) * CharactersPerToken);

    /// <summary>
    /// Model output that will reach prompts, headings and saved records, made safe: control characters and the bidi
    /// embedding, override and isolate characters are removed, every run of whitespace (line breaks included) becomes
    /// one space, and the result is cut to <paramref name="maxCharacters"/>, never in the middle of a surrogate pair.
    /// An empty result means the value had nothing in it.
    /// </summary>
    public static string OneLine(string? text, int maxCharacters)
    {
        var line = Whitespace().Replace(string.Concat((text ?? string.Empty).Where(c => !IsStripped(c))), " ").Trim();
        return line.Length <= maxCharacters ? line : Cut(line, maxCharacters).TrimEnd();
    }

    /// <summary>The most characters of a model reply that are saved in a chat.</summary>
    public const int MaxSavedReplyCharacters = 4000;

    /// <summary>
    /// A model reply as it is saved in a chat: line breaks and tabs kept, other control characters and the bidi
    /// characters removed, and cut to <see cref="MaxSavedReplyCharacters"/> with a marker that says so. A reply can
    /// quote a page, so what is saved is bounded.
    /// </summary>
    public static string SavedReply(string text)
    {
        var clean = string.Concat(text.Where(c => c is '\n' or '\t' || !IsStripped(c) && !char.IsControl(c)));
        return clean.Length <= MaxSavedReplyCharacters
            ? clean
            : Cut(clean, MaxSavedReplyCharacters) + $" [reply cut at {MaxSavedReplyCharacters:N0} characters]";
    }

    /// <summary>Text cut to at most <paramref name="maxCharacters"/>, never in the middle of a surrogate pair. Whitespace is kept as it is.</summary>
    public static string Cut(string text, int maxCharacters)
    {
        maxCharacters = Math.Max(0, maxCharacters);
        if (text.Length <= maxCharacters)
        {
            return text;
        }

        var end = maxCharacters;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
        {
            end--;
        }

        return text[..end];
    }

    // Controls other than whitespace (NUL, ESC, DEL), and U+200E, U+200F, U+061C, U+202A to U+202E and U+2066 to U+2069, which can make text
    // read in a different order from the order it is stored in.
    private static bool IsStripped(char c) =>
        (char.IsControl(c) && !char.IsWhiteSpace(c)) || c is '\u200E' or '\u200F' or '\u061C' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';

    /// <summary>
    /// Findings grouped under their source ID and title, most credible sources first, cut to fit.
    /// Only included sources whose page was read and that have findings appear. Extract gives findings only to read
    /// pages, but a run saved by 1.0.0 can hold findings from a search snippet, and a resume must not cite them.
    /// </summary>
    public static (string Text, IReadOnlySet<SourceId> Sources) FindingsBySource(ResearchState state, int maxCharacters)
    {
        var text = new StringBuilder();
        var used = new HashSet<SourceId>();
        var bySource = state.Findings.GroupBy(f => f.Source).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var source in state.Sources.Where(s => s.Included && s.PageRead && bySource.ContainsKey(s.Id)).OrderByDescending(s => s.Score?.Value ?? 0))
        {
            var block = new StringBuilder().Append(CultureInfo.InvariantCulture, $"[{source.Id}] {source.Title}\n");
            foreach (var finding in bySource[source.Id])
            {
                block.Append("- ").Append(finding.Text).Append('\n');
            }

            if (text.Length + block.Length > maxCharacters)
            {
                break;
            }

            text.Append(block).Append('\n');
            used.Add(source.Id);
        }

        return (text.ToString().TrimEnd(), used);
    }
}
