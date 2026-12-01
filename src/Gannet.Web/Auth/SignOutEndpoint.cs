using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Gannet.Web.Auth;

internal static class SignOutEndpoint
{
    public static void MapSignOut(this WebApplication app) =>
        app.MapPost("/signout", async (HttpContext context, AuthOptions auth) =>
        {
            if (auth.Mode is AuthMode.ApiKey or AuthMode.Oidc)
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }

            return Results.Redirect(auth.Mode == AuthMode.ApiKey ? "/signin" : "/");
        });
}
