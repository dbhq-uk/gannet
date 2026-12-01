using System.Security.Claims;

namespace Gannet.Web.Auth;

internal static class Principals
{
    public static ClaimsPrincipal For(string owner, bool admin, string scheme)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, owner) };
        if (admin)
        {
            claims.Add(new Claim(ClaimTypes.Role, "admin"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }
}
