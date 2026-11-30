using System.Security.Claims;
using Gannet.Core.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;

namespace Gannet.Web.Auth;

public static class GannetAuthentication
{
    public const string PolicyScheme = "gannet";
    public const string LocalScheme = "local";
    public const string ApiKeyScheme = "apikey";

    public static WebApplicationBuilder AddGannetAuthentication(this WebApplicationBuilder builder)
    {
        var auth = builder.Configuration.GetSection("Gannet:Auth").Get<AuthOptions>() ?? new AuthOptions();
        auth.Validate();
        builder.Services.AddSingleton(auth);

        var authentication = builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultScheme = PolicyScheme;
                o.DefaultChallengeScheme = PolicyScheme;
            })
            .AddPolicyScheme(PolicyScheme, "gannet", o => o.ForwardDefaultSelector = context => Select(context, auth))
            .AddScheme<AuthenticationSchemeOptions, LocalHandler>(LocalScheme, null)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyScheme, null);

        switch (auth.Mode)
        {
            case AuthMode.ApiKey:
                authentication.AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, o =>
                {
                    o.Cookie.Name = "gannet";
                    o.LoginPath = "/signin";
                    o.ExpireTimeSpan = TimeSpan.FromDays(30);
                    o.SlidingExpiration = true;
                    ConfigureCookie(o);
                });
                break;

            case AuthMode.Oidc:
                authentication
                    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, o =>
                    {
                        o.Cookie.Name = "gannet";
                        ConfigureCookie(o);
                        o.ForwardChallenge = OpenIdConnectDefaults.AuthenticationScheme;
                    })
                    .AddOpenIdConnect(o =>
                    {
                        o.Authority = auth.Oidc.Authority;
                        o.ClientId = auth.Oidc.ClientId;
                        o.ClientSecret = auth.Oidc.ClientSecret;
                        o.ResponseType = "code";
                        o.UsePkce = true;
                        o.MapInboundClaims = false;
                        o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                        o.Scope.Add("email");
                        o.Scope.Add("profile");
                        o.Events.OnTokenValidated = context =>
                        {
                            var owner = OidcOwner.From(context.Principal!);
                            if (owner is null)
                            {
                                context.Fail(OidcOwner.Missing);
                                return Task.CompletedTask;
                            }

                            context.Principal = Principals.For(owner, auth.IsAdmin(owner), CookieAuthenticationDefaults.AuthenticationScheme);
                            return Task.CompletedTask;
                        };
                    });
                break;
        }

        // Sign-in cookies are signed by Data Protection. Keep its keys on the storage volume so a restart or a deploy
        // does not sign everyone out.
        builder.Services.AddDataProtection()
            .SetApplicationName("gannet")
            .PersistKeysToFileSystem(new DirectoryInfo(KeyDirectory(builder.Configuration)));

        builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddHostedService<LoopbackGuard>();
        return builder;
    }

    private static void ConfigureCookie(CookieAuthenticationOptions o)
    {
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;

        // SameAsRequest, not Always: Dan's copy is plain HTTP over Tailscale, and a Secure cookie would never come back.
        // Behind HTTPS the cookie is Secure.
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    }

    /// <summary>The Data Protection key folder: keys under the storage path, as the run store does.</summary>
    internal static string KeyDirectory(IConfiguration configuration)
    {
        var storage = configuration.GetSection(GannetOptions.Section).Get<GannetOptions>()?.Storage.Path
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "gannet");
        return Path.Combine(storage, "keys");
    }

    /// <summary>API, OpenAPI and MCP calls use keys; browsers use the mode's sign-in.</summary>
    private static string Select(HttpContext context, AuthOptions auth)
    {
        var machine = context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/mcp")
            || context.Request.Path.StartsWithSegments("/openapi")
            || context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
        return auth.Mode switch
        {
            AuthMode.None => LocalScheme,
            _ when machine => ApiKeyScheme,
            _ => CookieAuthenticationDefaults.AuthenticationScheme,
        };
    }
}
