namespace Gannet.Web.Auth;

internal static class ReturnUrls
{
    /// <summary>The return URL if it is a path on this site, otherwise "/". Browsers read "/\host" and "//host" as another site.</summary>
    public static string Local(string? url) =>
        url is { Length: > 0 } && url[0] == '/' && !url.Contains('\\') && !url.StartsWith("//", StringComparison.Ordinal) && !url.Any(char.IsControl)
            ? url
            : "/";
}
