using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Gannet.Core.Domain;

namespace Gannet.Core.Citations;

public sealed record NumberedSections(IReadOnlyList<ReportSection> Sections, IReadOnlyList<Reference> References);

/// <summary>
/// Turns checked [S&lt;n&gt;] citations into [1], [2], ... in order of first use, and builds the reference list.
/// Code (fenced blocks and inline spans) is left as written, because <see cref="CitationChecker"/> never checks it.
/// </summary>
public static partial class CitationNumberer
{
    [GeneratedRegex(@"\[(?<id>S[0-9]+)\]")]
    private static partial Regex SourceCitation();

    [GeneratedRegex(@"\[(?<n>[0-9]+)\]")]
    private static partial Regex TypedNumber();

    /// <summary>
    /// A number in brackets that the model typed is not a citation. It is marked with a word joiner (U+2060, invisible)
    /// after the bracket, so the only "[n]" left in a report is one this class wrote, and a reader of the report (the Run
    /// page links each "[n]" to its reference) can trust that.
    /// </summary>
    private static string MarkTyped(string prose) => TypedNumber().Replace(prose, "[\u2060${n}]");

    public static NumberedSections Number(IReadOnlyList<ReportSection> sections, IReadOnlyList<Source> sources, ICitationStyle style, DateOnly accessed)
    {
        var byId = sources.ToDictionary(s => s.Id);
        var numbers = new Dictionary<SourceId, int>();
        var references = new List<Reference>();

        string Replace(Match m)
        {
            // CitationChecker has already removed anything malformed or unknown; this drops it rather than throw.
            if (!SourceId.TryParse(m.Groups["id"].Value, out var id) || !byId.TryGetValue(id, out var source))
            {
                return string.Empty;
            }

            if (!numbers.TryGetValue(id, out var number))
            {
                number = numbers.Count + 1;
                numbers[id] = number;
                references.Add(new Reference(number, id, source.Url, source.Title, style.Format(new ReferenceSource(source.Url, source.Title), accessed)));
            }

            return string.Create(CultureInfo.InvariantCulture, $"[{number}]");
        }

        var renumbered = sections.Select(section => section with { Markdown = NumberProse(section.Markdown, Replace) }).ToList();
        return new NumberedSections(renumbered, references);
    }

    private static string NumberProse(string markdown, MatchEvaluator replace)
    {
        var output = new StringBuilder(markdown.Length);
        var last = 0;
        foreach (var code in MarkdownCode.Find(markdown))
        {
            output.Append(SourceCitation().Replace(MarkTyped(markdown[last..code.Start]), replace));
            output.Append(markdown, code.Start, code.End - code.Start);
            last = code.End;
        }

        output.Append(SourceCitation().Replace(MarkTyped(markdown[last..]), replace));
        return output.ToString();
    }
}
