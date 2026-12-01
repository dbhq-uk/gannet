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
        var path = url.AbsolutePath.TrimEnd('/');
        return url.IsAbsoluteUri ? url.Host + path : url.ToString();
    }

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
}
