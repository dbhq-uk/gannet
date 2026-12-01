using System.Text.RegularExpressions;

namespace Gannet.Web.Components.Run;

internal static partial class ReportPatterns
{
    [GeneratedRegex(@"\[(\d+)\]")]
    public static partial Regex CitedNumbers();

    /// <summary>An HTML tag, or a bracketed number. Matching tags first lets the replacement skip text inside them.</summary>
    [GeneratedRegex(@"<[^>]*>|\[(?<n>\d+)\]")]
    public static partial Regex Tokens();

    [GeneratedRegex(@"^\s*(\d+[.)]|[-*+])\s")]
    public static partial Regex ListStart();
}
