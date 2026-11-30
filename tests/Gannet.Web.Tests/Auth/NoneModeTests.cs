using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests.Auth;

public sealed class NoneModeTests : IDisposable
{
    private readonly GannetFactory factory = new([]);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task Everything_answers_on_loopback_without_credentials()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Fact(Skip = "Needs the REST API from Task 35")]
    public async Task The_api_answers_on_loopback_without_credentials()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/services")).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/healthz")]
    [InlineData("/api/services")]
    public async Task A_request_from_another_machine_is_refused(string path)
    {
        var remote = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse("10.0.0.5")))));
        var response = await remote.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("only answers on this machine", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Allowing_the_network_lets_it_through()
    {
        var open = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Gannet:Auth:AllowUnauthenticatedNetwork", "true");
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse("10.0.0.5"))));
        });
        Assert.Equal(HttpStatusCode.OK, (await open.CreateClient().GetAsync("/")).StatusCode);
    }
}
