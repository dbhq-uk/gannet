namespace Gannet.Research.Runs;

/// <summary>Who is asking. Front ends build this from the signed-in user; "local" in None mode.</summary>
public sealed record Caller(string Owner, bool IsAdmin)
{
    public static Caller Local { get; } = new("local", true);

    public bool CanSee(string owner) => IsAdmin || string.Equals(owner, Owner, StringComparison.Ordinal);
}

public static class CallerFactory
{
    /// <summary>The signed-in user as a Caller. No user (stdio MCP, the CLI) is the local admin.</summary>
    public static Caller From(System.Security.Claims.ClaimsPrincipal? user) =>
        user?.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name }
            ? new Caller(name, user.IsInRole("admin"))
            : Caller.Local;
}
