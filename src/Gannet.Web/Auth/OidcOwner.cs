using System.Security.Claims;

namespace Gannet.Web.Auth;

/// <summary>Which claim names the owner of a run when someone signs in through OpenID Connect.</summary>
internal static class OidcOwner
{
    public const string Missing = "gannet could not tell who you are: the sign-in provider sent no preferred_username, email or sub claim.";

    /// <summary>
    /// The owner, taken from preferred_username, then email, then sub. Null when none is present. An email the provider
    /// says is not verified is skipped: anyone could claim an address in the Admins list.
    /// </summary>
    public static string? From(ClaimsPrincipal principal)
    {
        var emailVerified = !string.Equals(principal.FindFirstValue("email_verified"), "false", StringComparison.OrdinalIgnoreCase);
        return new[] { "preferred_username", emailVerified ? "email" : null, "sub" }
            .Select(claim => claim is null ? null : principal.FindFirstValue(claim))
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
    }
}
