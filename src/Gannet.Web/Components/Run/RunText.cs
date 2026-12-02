using System.Globalization;
using Gannet.Core.Domain;

namespace Gannet.Web.Components.Run;

/// <summary>Small formatting rules the Run page's pieces share.</summary>
public static class RunText
{
    public static string Level(CredibilityLevel level) => level.ToString().ToLowerInvariant();

    /// <summary>"a.example/dive": the host and path, without the scheme or a trailing slash.</summary>
    public static string HostPath(Uri url)
    {
        return url.IsAbsoluteUri ? url.Host + url.AbsolutePath.TrimEnd('/') : url.ToString();
    }

    /// <summary>The Reader column for a cited source: the reader that fetched its page, or "search result only" when only its search result was ever seen. "-" when the run has no such source.</summary>
    public static string ReaderText(Source? source) => source is null ? "-" : source.Reader ?? "search result only";

    /// <summary>Only http and https addresses become links. A model or a search result could name anything else.</summary>
    public static bool IsWeb(Uri url) => url.IsAbsoluteUri && url.Scheme is "http" or "https";

    /// <summary>"3m 12s", "48s", "1h 2m".</summary>
    public static string Duration(TimeSpan span)
    {
        var total = (long)Math.Round(span.TotalSeconds);
        return total switch
        {
            < 60 => string.Create(CultureInfo.InvariantCulture, $"{total}s"),
            < 3600 => string.Create(CultureInfo.InvariantCulture, $"{total / 60}m {total % 60}s"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{total / 3600}h {total % 3600 / 60}m"),
        };
    }

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Percent(double fraction) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(fraction * 100):0}%");

    private static readonly System.Text.RegularExpressions.Regex Stopped = new(@"^The run stopped at (?<step>[a-z-]+): (?<why>.*)$", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex Unexpected = new(@"^The run failed \([A-Za-z0-9_.`]+\)\.?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>What a failed run's banner says, in gannet's own words: what happened and what to do. The saved reason is turned into plain English; an exception's type name or a step's id is never shown.</summary>
    public static string FailureText(string saved)
    {
        if (Unexpected.IsMatch(saved))
        {
            return "The run failed for a reason gannet did not expect. Resume it to try again. If it fails again, look in the gannet log.";
        }

        var stopped = Stopped.Match(saved);
        if (!stopped.Success)
        {
            return saved;
        }

        var when = stopped.Groups["step"].Value switch
        {
            "plan" => "while planning",
            "search-agent" or "fixed-search" => "while searching",
            "score" => "while weighing the sources",
            "extract" => "while reading the sources",
            "gap-check" => "while checking for gaps",
            "write" => "while writing",
            "assemble" => "while putting the report together",
            _ => "part way through",
        };
        var why = stopped.Groups["why"].Value;
        const string none = "Only 0 usable sources were";
        if (why.StartsWith(none, StringComparison.Ordinal))
        {
            why = "No usable sources were" + why[none.Length..];
        }

        return $"The run stopped {when}. {why}";
    }
}
