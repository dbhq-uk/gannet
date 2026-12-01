using System.Security.Claims;
using Gannet.Research.Runs;
using ModelContextProtocol;

namespace Gannet.Research.Mcp;

/// <summary>What the tools need to know about how they are being served: HTTP (with a signed-in user and a host name) or stdio (the local user).</summary>
public interface IMcpTransport
{
    /// <summary>True when each call arrives as an HTTP request, so a missing user means "not signed in".</summary>
    bool IsHttp { get; }

    /// <summary>The scheme and host of the current request, such as <c>https://gannet.example</c>. Null over stdio.</summary>
    string? BaseUrl { get; }

    /// <summary>Whether the browser UI is served, so a live link is worth giving.</summary>
    bool UiEnabled { get; }
}

/// <summary>The CLI's transport: no user, no host name.</summary>
public sealed class StdioMcpTransport : IMcpTransport
{
    public bool IsHttp => false;

    public string? BaseUrl => null;

    public bool UiEnabled => true;
}

internal static class McpCallers
{
    /// <summary>
    /// Decided by transport, not by the user's nullness alone: over HTTP a missing user is refused, and only stdio gets
    /// <see cref="Caller.Local"/>. A user who is not signed in is refused as an invalid request, never an internal error.
    /// </summary>
    public static Caller For(bool isHttp, ClaimsPrincipal? user)
    {
        try
        {
            return isHttp && user is null ? throw new SignedOutCallerException() : CallerFactory.From(user);
        }
        catch (SignedOutCallerException e)
        {
            throw new McpProtocolException(e.Message, McpErrorCode.InvalidRequest);
        }
    }
}
