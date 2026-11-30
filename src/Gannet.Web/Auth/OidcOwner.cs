using System.Security.Claims;

namespace Gannet.Web.Auth;

/// <summary>Which claim names the owner of a run when someone signs in through OpenID Connect.</summary>
internal static class OidcOwner
{
    public const string Missing = "gannet could not tell who you are: the sign-in provider sent no preferred_username, email or sub claim.";

    /// <summary>The owner, taken from preferred_username, then email, then sub. Null when none is present.</summary>
    public static string? From(ClaimsPrincipal principal) =>
        new[] { "preferred_username", "email", "sub" }
            .Select(principal.FindFirstValue)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
