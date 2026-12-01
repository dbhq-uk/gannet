using Gannet.Research.Mcp;

namespace Gannet.Web.Auth;

/// <summary>The web host's MCP transport: the request's own scheme and host stand in for a public URL.</summary>
internal sealed class HttpMcpTransport(IHttpContextAccessor accessor, bool uiEnabled) : IMcpTransport
{
    public bool IsHttp => true;

    public string? BaseUrl => accessor.HttpContext is { } http ? $"{http.Request.Scheme}://{http.Request.Host}" : null;

    public bool UiEnabled => uiEnabled;
}
