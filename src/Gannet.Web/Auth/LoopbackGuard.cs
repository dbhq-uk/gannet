using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Gannet.Web.Auth;

/// <summary>
/// None mode has no sign-in, so it must not be reachable from another machine. At start it stops the host if it
/// is bound beyond loopback; on every request it refuses anything not from this machine.
/// </summary>
public sealed partial class LoopbackGuard(IServer server, IHostApplicationLifetime lifetime, AuthOptions auth, ILogger<LoopbackGuard> log) : IHostedService
{
    public const string Refusal = "gannet is in None sign-in mode and only answers on this machine. Set Gannet:Auth:Mode to ApiKey or Oidc to use it from elsewhere.";

    public static bool IsLoopbackOnly(IEnumerable<string> addresses) => addresses.All(a =>
    {
        var normalised = a.Replace("://+", "://0.0.0.0", StringComparison.Ordinal).Replace("://*", "://0.0.0.0", StringComparison.Ordinal);
        return Uri.TryCreate(normalised, UriKind.Absolute, out var uri) && uri.IsLoopback;
    });

    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "[::1]"];
    private static readonly string[] ProxyHeaders = ["X-Forwarded-For", "X-Forwarded-Host", "Forwarded"];

    /// <summary>
    /// A request this machine's own user made. Loopback is not enough: a proxy on this machine connects from loopback, and a web
    /// page can make a browser reach localhost under another name (DNS rebinding) or post to it from another site.
    /// </summary>
    public static bool IsLocalRequest(HttpRequest request, IPAddress? remote)
    {
        if (remote is not null && !IPAddress.IsLoopback(remote))
        {
            return false;
        }

        if (!LocalHosts.Contains(request.Host.Host, StringComparer.OrdinalIgnoreCase) || ProxyHeaders.Any(request.Headers.ContainsKey))
        {
            return false;
        }

        return HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || IsSameOrigin(request);
    }

    /// <summary>A write with no Origin is not from a browser page. One with an Origin must name this host and port.</summary>
    private static bool IsSameOrigin(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Origin", out var values))
        {
            return true;
        }

        if (!Uri.TryCreate(values.ToString(), UriKind.Absolute, out var origin))
        {
            return false;
        }

        var port = request.Host.Port ?? (string.Equals(origin.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return string.Equals(origin.Host.Trim('[', ']'), request.Host.Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase) && origin.Port == port;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (auth.Mode != AuthMode.None || auth.AllowUnauthenticatedNetwork)
        {
            return Task.CompletedTask;
        }

        lifetime.ApplicationStarted.Register(() =>
        {
            var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
            if (!IsLoopbackOnly(addresses))
            {
                LogRefused(log, string.Join(", ", addresses));
                Environment.ExitCode = 1;
                lifetime.StopApplication();
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Critical, Message = "Refusing to run: None sign-in mode is listening on {Addresses}. " + Refusal)]
    private static partial void LogRefused(ILogger logger, string addresses);
}

public static class LoopbackGuardExtensions
{
    public static IApplicationBuilder UseGannetLoopbackGuard(this IApplicationBuilder app)
    {
        var auth = app.ApplicationServices.GetRequiredService<AuthOptions>();
        if (auth.Mode != AuthMode.None || auth.AllowUnauthenticatedNetwork)
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            if (!LoopbackGuard.IsLocalRequest(context.Request, context.Connection.RemoteIpAddress))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync(LoopbackGuard.Refusal);
                return;
            }

            await next(context);
        });
    }
}
