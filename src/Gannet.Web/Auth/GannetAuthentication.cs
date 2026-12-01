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

        var publicUrl = builder.Configuration[$"{GannetOptions.Section}:PublicUrl"];
        var behindHttps = publicUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;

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
                    ConfigureCookie(o, behindHttps);
                    o.Events.OnValidatePrincipal = context => ValidateKeySession(context, auth);
                });
                break;

            case AuthMode.Oidc:
                authentication
                    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, o =>
                    {
                        o.Cookie.Name = "gannet";
                        ConfigureCookie(o, behindHttps);
                        o.Events.OnValidatePrincipal = context => RefreshAdmin(context, auth);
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
                        if (behindHttps)
                        {
                            // The proxy ended TLS, so the request looks like http. Say what the browser really used, both when
                            // asking the provider to sign in and when swapping the code for tokens, which must send the same address.
                            var redirectUri = publicUrl!.TrimEnd('/') + o.CallbackPath;
                            o.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
                            o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                            o.Events.OnRedirectToIdentityProvider = context =>
                            {
                                context.ProtocolMessage.RedirectUri = redirectUri;
                                return Task.CompletedTask;
                            };
                            o.Events.OnAuthorizationCodeReceived = context =>
                            {
                                context.TokenEndpointRequest!.RedirectUri = redirectUri;
                                return Task.CompletedTask;
                            };
                        }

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
        builder.Services.AddHostedService<AuthWarnings>();
        return builder;
    }

    private static void ConfigureCookie(CookieAuthenticationOptions o, bool behindHttps)
    {
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;

        // A proxy that ends TLS makes every request look like http, so SameAsRequest would never set Secure there. When
        // Gannet:PublicUrl is https the cookie is always Secure. Otherwise it follows the request, because Dan's copy is plain
        // HTTP over Tailscale and a Secure cookie would never come back.
        o.Cookie.SecurePolicy = behindHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    }

    /// <summary>A key's cookie lasts only while the key is still configured, and its admin status is the current one.</summary>
    private static async Task ValidateKeySession(CookieValidatePrincipalContext context, AuthOptions auth)
    {
        var name = context.Principal?.Identity?.Name;
        if (name is null || !auth.ApiKeys.Any(k => string.Equals(k.Name, name, StringComparison.Ordinal)))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        await RefreshAdmin(context, auth);
    }

    private static Task RefreshAdmin(CookieValidatePrincipalContext context, AuthOptions auth)
    {
        if (context.Principal?.Identity?.Name is { } name)
        {
            context.ReplacePrincipal(Principals.For(name, auth.IsAdmin(name), CookieAuthenticationDefaults.AuthenticationScheme));
        }

        return Task.CompletedTask;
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
