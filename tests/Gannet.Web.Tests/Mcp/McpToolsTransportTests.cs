using System.IO.Pipelines;
using System.Security.Claims;
using Gannet.Core.Configuration;
using Gannet.Core.Domain;
using Gannet.Research.Mcp;
using Gannet.Web.Tests.Ui;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Gannet.Web.Tests.Mcp;

/// <summary>The tools pick the caller from the transport they are served over. These go through <see cref="GannetMcpTools"/> itself, not the helper alone.</summary>
public sealed class McpToolsTransportTests : IAsyncDisposable
{
    private sealed class Transport(bool isHttp) : IMcpTransport
    {
        public bool IsHttp { get; } = isHttp;

        public string? BaseUrl => IsHttp ? "https://gannet.example" : null;

        public bool UiEnabled => true;
    }

    private readonly FakeRunService runs = new();
    private readonly Pipe pipe = new();
    private readonly McpServer server;

    public McpToolsTransportTests()
    {
        runs.Runs["r-local"] = FakeRunService.Record("r-local", RunStatus.Completed, owner: "local");
        runs.Runs["r-dan"] = FakeRunService.Record("r-dan", RunStatus.Completed, owner: "dan");
        server = McpServer.Create(new StreamServerTransport(pipe.Reader.AsStream(), pipe.Writer.AsStream()), new McpServerOptions());
    }

    public async ValueTask DisposeAsync()
    {
        await server.DisposeAsync();
        await pipe.Reader.CompleteAsync();
        await pipe.Writer.CompleteAsync();
    }

    private GannetMcpTools Tools(bool isHttp) =>
        new(runs, null!, null!, Options.Create(new GannetOptions()), new Transport(isHttp));

    private RequestContext<CallToolRequestParams> Context(ClaimsPrincipal? user)
    {
        var request = new JsonRpcRequest { Method = "tools/call", Id = new RequestId(1), Context = new JsonRpcMessageContext { User = user } };
        return new RequestContext<CallToolRequestParams>(server, request, new CallToolRequestParams { Name = "list_runs" });
    }

    private static ClaimsPrincipal SignedIn(string name) => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "test"));

    [Fact]
    public async Task Over_http_a_missing_principal_is_an_invalid_request()
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(() => Tools(isHttp: true).ListRunsAsync(Context(null)));
        Assert.Equal(McpErrorCode.InvalidRequest, error.ErrorCode);
    }

    [Fact]
    public async Task Over_http_an_unauthenticated_principal_is_an_invalid_request()
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(() => Tools(isHttp: true).ListRunsAsync(Context(new ClaimsPrincipal(new ClaimsIdentity()))));
        Assert.Equal(McpErrorCode.InvalidRequest, error.ErrorCode);
    }

    [Fact]
    public async Task Over_stdio_a_missing_principal_is_the_local_caller()
    {
        var result = await Tools(isHttp: false).ListRunsAsync(Context(null));

        Assert.Equal("r-local", Assert.Single(result.Runs).Id);
    }

    [Fact]
    public async Task Over_http_a_signed_in_principal_sees_only_its_own_runs()
    {
        var result = await Tools(isHttp: true).ListRunsAsync(Context(SignedIn("dan")));

        Assert.Equal("r-dan", Assert.Single(result.Runs).Id);
    }
}
