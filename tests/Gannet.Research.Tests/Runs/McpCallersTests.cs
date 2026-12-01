using System.Security.Claims;
using Gannet.Research.Mcp;
using Gannet.Research.Runs;
using ModelContextProtocol;

namespace Gannet.Research.Tests.Runs;

public class McpCallersTests
{
    private static ClaimsPrincipal SignedIn(string name, params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, name), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    [Fact]
    public void Over_stdio_no_user_is_the_local_user()
    {
        Assert.Same(Caller.Local, McpCallers.For(isHttp: false, user: null));
    }

    [Fact]
    public void Over_http_no_user_is_refused_and_never_the_local_user()
    {
        var e = Assert.Throws<McpProtocolException>(() => McpCallers.For(isHttp: true, user: null));
        Assert.Equal(McpErrorCode.InvalidRequest, e.ErrorCode);
    }

    [Fact]
    public void An_unauthenticated_user_is_refused_on_either_transport()
    {
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.Equal(McpErrorCode.InvalidRequest, Assert.Throws<McpProtocolException>(() => McpCallers.For(true, anonymous)).ErrorCode);
        Assert.Equal(McpErrorCode.InvalidRequest, Assert.Throws<McpProtocolException>(() => McpCallers.For(false, anonymous)).ErrorCode);
    }

    [Fact]
    public void A_signed_in_user_is_the_owner()
    {
        var caller = McpCallers.For(true, SignedIn("dan"));
        Assert.Equal("dan", caller.Owner);
        Assert.False(caller.IsAdmin);
        Assert.True(McpCallers.For(true, SignedIn("root", "admin")).IsAdmin);
    }
}
