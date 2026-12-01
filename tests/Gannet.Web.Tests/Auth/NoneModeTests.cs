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

    [Fact]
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

    private static HttpRequestMessage Request(HttpMethod method, string path, string? host = null, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method, path);
        if (host is not null)
        {
            request.Headers.Host = host;
        }

        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        return request;
    }

    private async Task<HttpStatusCode> SendAsync(GannetFactory host, HttpRequestMessage request)
    {
        using var response = await host.CreateClient().SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            Assert.Contains("only answers on this machine", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        return response.StatusCode;
    }

    [Theory]
    [InlineData("gannet.example")]
    [InlineData("gannet.example:8080")]
    [InlineData("localhost.evil.example")]
    [InlineData("100.119.115.1")]
    public async Task A_loopback_request_for_another_host_name_is_refused(string host)
    {
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(factory, Request(HttpMethod.Get, "/api/services", host)));
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost:5080")]
    [InlineData("LOCALHOST")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("[::1]")]
    [InlineData("[::1]:8080")]
    public async Task A_loopback_host_name_is_served_on_any_port(string host)
    {
        Assert.Equal(HttpStatusCode.OK, await SendAsync(factory, Request(HttpMethod.Get, "/api/services", host)));
    }

    [Theory]
    [InlineData("X-Forwarded-For", "203.0.113.9")]
    [InlineData("X-Forwarded-Host", "gannet.example")]
    [InlineData("Forwarded", "for=203.0.113.9")]
    public async Task A_request_through_a_proxy_is_refused(string header, string value)
    {
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(factory, Request(HttpMethod.Get, "/api/services", null, (header, value))));
    }

    [Fact]
    public async Task A_proxy_does_not_matter_when_the_network_is_allowed()
    {
        var open = factory.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:AllowUnauthenticatedNetwork", "true"));
        using var request = Request(HttpMethod.Get, "/api/services", "gannet.example", ("X-Forwarded-For", "203.0.113.9"));
        using var response = await open.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "https://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("POST", "http://localhost:9999", HttpStatusCode.Forbidden)]
    [InlineData("DELETE", "https://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("POST", "null", HttpStatusCode.Forbidden)]
    [InlineData("POST", "http://localhost", HttpStatusCode.NotFound)]
    [InlineData("GET", "https://evil.example", HttpStatusCode.NotFound)]
    public async Task A_cross_site_write_is_refused_and_a_same_site_one_is_not(string method, string origin, HttpStatusCode expected)
    {
        Assert.Equal(expected, await SendAsync(factory, Request(new HttpMethod(method), "/api/runs/r_none/cancel", null, ("Origin", origin))));
    }

    [Fact]
    public async Task A_write_with_no_origin_is_served()
    {
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(factory, Request(HttpMethod.Post, "/api/runs/r_none/cancel")));
    }
}
