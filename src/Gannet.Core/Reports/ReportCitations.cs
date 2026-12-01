using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Gannet.Core.Citations;

namespace Gannet.Core.Reports;

/// <summary>
/// Shows which "[n]" in a finished report are citations. Only the numberer's recorded positions decide: nothing here (and
/// nothing that calls it) finds a citation by reading "[n]" out of text, so a "[1]" the model typed in prose, code, a title,
/// an objective or the question stays plain.
/// </summary>
public static partial class ReportCitations
{
    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex Number();

    /// <summary>
    /// A random token for one rendering. It is put in the link of each real citation so the renderer can tell those links from any
    /// the report's own text holds; the text was written before the token existed, so it cannot name it.
    /// </summary>
    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    /// <summary>
    /// The positions of the "[n]" in reports saved before gannet recorded them: every "[n]" outside code. This is the old
    /// meaning of such a report, and is used only when the saved run has no recorded positions (null), never as a guess for a
    /// new report.
    /// </summary>
    public static IReadOnlyList<int> LegacyOffsets(string markdown)
    {
        var offsets = new List<int>();
        var last = 0;
        foreach (var code in MarkdownCode.Find(markdown))
        {
            offsets.AddRange(Number().Matches(markdown[last..code.Start]).Select(m => last + m.Index));
            last = code.End;
        }

        offsets.AddRange(Number().Matches(markdown[last..]).Select(m => last + m.Index));
        return offsets;
    }

    /// <summary>
    /// Returns the Markdown with each recorded citation written as a link to <c>#cite-token-n</c>, for
    /// <see cref="ReportExporters.RenderHtmlFragment(string, string?)"/> to turn into a citation link. A position that does not
    /// start a "[n]" in this text is ignored.
    /// </summary>
    public static string Mark(string markdown, IReadOnlyList<int>? offsets, string token)
    {
        var positions = offsets ?? LegacyOffsets(markdown);
        var output = new StringBuilder(markdown.Length + positions.Count * 24);
        var last = 0;
        foreach (var at in positions.Distinct().Order())
        {
            if (at < last || at >= markdown.Length || Number().Match(markdown, at) is not { Success: true, Index: var index } m || index != at)
            {
                continue;
            }

            var n = m.Groups[1].Value;
            output.Append(markdown, last, at - last).Append(CultureInfo.InvariantCulture, $"[\\[{n}\\]](#cite-{token}-{n})");
            last = at + m.Length;
        }

        return output.Append(markdown, last, markdown.Length - last).ToString();
    }
}
