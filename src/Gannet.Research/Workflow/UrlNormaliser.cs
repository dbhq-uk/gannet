namespace Gannet.Research.Workflow;

/// <summary>
/// A key for spotting the same page found twice: lower-case scheme and host (punycode) without www, no user info,
/// default port, fragment or trailing slash on a path, and the query parameters sorted with the tracking ones
/// (utm_*, gclid, fbclid, mc_eid) removed. The rest of the query is kept, because it picks the page on many sites.
/// </summary>
public static class UrlNormaliser
{
    public static string Key(Uri url)
    {
        var host = url.IdnHost.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        var path = url.AbsolutePath.Length > 1 ? url.AbsolutePath.TrimEnd('/') : url.AbsolutePath;
        var kept = url.Query
            .TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair => !IsTracking(pair))
            .Order(StringComparer.Ordinal)
            .ToList();
        var port = url.IsDefaultPort ? string.Empty : $":{url.Port}";
        var query = kept.Count > 0 ? "?" + string.Join('&', kept) : string.Empty;
        return $"{url.Scheme.ToLowerInvariant()}://{host}{port}{path}{query}";
    }

    private static bool IsTracking(string pair)
    {
        var equals = pair.IndexOf('=', StringComparison.Ordinal);
        var name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
        return name.StartsWith("utm_", StringComparison.OrdinalIgnoreCase)
            || name.Equals("gclid", StringComparison.OrdinalIgnoreCase)
            || name.Equals("fbclid", StringComparison.OrdinalIgnoreCase)
            || name.Equals("mc_eid", StringComparison.OrdinalIgnoreCase);
    }
}
