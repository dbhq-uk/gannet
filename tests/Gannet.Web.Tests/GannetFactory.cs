using System.Security.Claims;
using Gannet.Core.Models;
using Gannet.TestSupport;
using Gannet.Web.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests;

/// <summary>The real web host over the scripted world, with settings per test class.</summary>
public sealed class GannetFactory(Dictionary<string, string?> settings) : WebApplicationFactory<Program>
{
    private readonly string storage = Path.Combine(Path.GetTempPath(), "gannet-web-" + Guid.NewGuid().ToString("N"));

    public ScriptedResearch World { get; } = new();

    public string StoragePath => storage;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Gannet:Storage:Path", storage);
        builder.UseSetting("Gannet:Budget:MaxRounds", "0");
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            ScriptedServices.Register(services, World, new ModelCapabilities(8192, false));
            services.AddSingleton<IStartupFilter>(new ProbeEndpoints());
        });
    }

    /// <summary>Throw-away routes under /api and /mcp, in tests only, so the sign-in rules for those prefixes can be tested before the real ones exist.</summary>
    private sealed class ProbeEndpoints : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            var routes = (IEndpointRouteBuilder)app.Properties["__EndpointRouteBuilder"]!;
            routes.MapGet("/api/_probe", (ClaimsPrincipal user) => user.Identity?.Name);
            routes.MapGet("/mcp/_probe", (ClaimsPrincipal user) => user.Identity?.Name);

            // Browser-session probes, outside /api so the sign-in cookie decides. _issue hands out a cookie as sign-in would.
            routes.MapGet("/_whoami", (ClaimsPrincipal user) => $"{user.Identity?.Name}|{user.IsInRole("admin")}");
            routes.MapGet("/_issue", async (HttpContext http, string name, bool admin) =>
            {
                await http.SignInAsync("Cookies", Principals.For(name, admin, "Cookies"));
                return Results.Ok();
            }).AllowAnonymous();
        };
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(storage))
        {
            Directory.Delete(storage, true);
        }
    }
}
