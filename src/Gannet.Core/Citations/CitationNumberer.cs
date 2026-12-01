using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Gannet.Core.Domain;

namespace Gannet.Core.Citations;

/// <summary>
/// The numbered sections and the reference list. <paramref name="CitationOffsets"/> holds, for each section, where in that
/// section's numbered Markdown each real citation begins (the "[" of the "[n]" the numberer wrote). It is the only record of
/// which "[n]" are citations: a "[1]" the model typed looks the same in the text and is not in this list.
/// </summary>
public sealed record NumberedSections(IReadOnlyList<ReportSection> Sections, IReadOnlyList<Reference> References, IReadOnlyList<IReadOnlyList<int>> CitationOffsets);

/// <summary>
/// Turns checked [S&lt;n&gt;] citations into [1], [2], ... in order of first use, builds the reference list, and records
/// the position of every citation it wrote. The text itself carries no marker, so exports stay plain; what is a citation is
/// decided by those positions, never by finding "[n]" in text. Code (fenced blocks and inline spans) is left as written,
/// because <see cref="CitationChecker"/> never checks it.
/// </summary>
public static partial class CitationNumberer
{
    [GeneratedRegex(@"\[(?<id>S[0-9]+)\]")]
    private static partial Regex SourceCitation();

    public static NumberedSections Number(IReadOnlyList<ReportSection> sections, IReadOnlyList<Source> sources, ICitationStyle style, DateOnly accessed)
    {
        var byId = sources.ToDictionary(s => s.Id);
        var numbers = new Dictionary<SourceId, int>();
        var references = new List<Reference>();

        // CitationChecker has already removed anything malformed or unknown; this drops it rather than throw.
        string? Number(Match m)
        {
            if (!SourceId.TryParse(m.Groups["id"].Value, out var id) || !byId.TryGetValue(id, out var source))
            {
                return null;
            }

            if (!numbers.TryGetValue(id, out var number))
            {
                number = numbers.Count + 1;
                numbers[id] = number;
                references.Add(new Reference(number, id, source.Url, source.Title, style.Format(new ReferenceSource(source.Url, source.Title), accessed)));
            }

            return string.Create(CultureInfo.InvariantCulture, $"[{number}]");
        }

        var renumbered = new List<ReportSection>();
        var offsets = new List<IReadOnlyList<int>>();
        foreach (var section in sections)
        {
            var at = new List<int>();
            renumbered.Add(section with { Markdown = NumberProse(section.Markdown, Number, at) });
            offsets.Add(at);
        }

        return new NumberedSections(renumbered, references, offsets);
    }

    private static string NumberProse(string markdown, Func<Match, string?> number, List<int> offsets)
    {
        var output = new StringBuilder(markdown.Length);

        void Prose(string text)
        {
            var from = 0;
            foreach (var m in SourceCitation().Matches(text).Cast<Match>())
            {
                output.Append(text, from, m.Index - from);
                from = m.Index + m.Length;
                if (number(m) is { } numbered)
                {
                    offsets.Add(output.Length);
                    output.Append(numbered);
                }
            }

            output.Append(text, from, text.Length - from);
        }

        var last = 0;
        foreach (var code in MarkdownCode.Find(markdown))
        {
            Prose(markdown[last..code.Start]);
            output.Append(markdown, code.Start, code.End - code.Start);
            last = code.End;
        }

        Prose(markdown[last..]);
        return output.ToString();
    }
}
