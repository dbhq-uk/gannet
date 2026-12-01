namespace Gannet.Research.Runs;

/// <summary>Who is asking. Front ends build this from the signed-in user; "local" in None mode.</summary>
public sealed record Caller(string Owner, bool IsAdmin)
{
    public static Caller Local { get; } = new("local", true);

    /// <summary>Owners match regardless of case, as in the run store and the Admins list, so get and list agree.</summary>
    public bool CanSee(string owner) => IsAdmin || string.Equals(owner, Owner, StringComparison.OrdinalIgnoreCase);
}

public static class CallerFactory
{
    /// <summary>
    /// The signed-in user as a Caller. Only no user at all (stdio MCP, the CLI) is the local admin. A user who is
    /// not authenticated is refused, never given the local admin's access.
    /// </summary>
    public static Caller From(System.Security.Claims.ClaimsPrincipal? user)
    {
        if (user is null)
        {
            return Caller.Local;
        }

        return user.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name }
            ? new Caller(name, user.IsInRole("admin"))
            : throw new SignedOutCallerException();
    }
}

/// <summary>The request reached a handler without a signed-in user. Front ends turn it into 401.</summary>
public sealed class SignedOutCallerException() : Exception("The request is not signed in.");
