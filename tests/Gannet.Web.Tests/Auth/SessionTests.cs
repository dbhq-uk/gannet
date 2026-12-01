using System.Net;
using System.Net.Http.Headers;
using Gannet.Core.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Gannet.Web.Tests.Auth;

/// <summary>A sign-in cookie must not outlive the configuration that issued it.</summary>
public sealed class SessionTests : IDisposable
{
    private static readonly WebApplicationFactoryClientOptions NoRedirects = new() { AllowAutoRedirect = false };

    private static Dictionary<string, string?> Settings(string mode)
    {
        var settings = mode == "ApiKey"
            ? ApiKeyModeTests.Settings()
            : new Dictionary<string, string?>
            {
                ["Gannet:Auth:Mode"] = "Oidc",
                ["Gannet:Auth:Oidc:Authority"] = "https://id.example",
                ["Gannet:Auth:Oidc:ClientId"] = "gannet",
                ["Gannet:Auth:ApiKeys:0:Name"] = "dan",
                ["Gannet:Auth:ApiKeys:0:Sha256"] = ApiKeys.Hash(ApiKeyModeTests.DanKey),
            };
        settings["Gannet:Auth:Admins:0"] = "dan";
        return settings;
    }

    private readonly GannetFactory apiKey = new(Settings("ApiKey"));
    private readonly GannetFactory oidc = new(Settings("Oidc"));

    public void Dispose()
    {
        apiKey.Dispose();
        oidc.Dispose();
    }

    private static async Task<string> CookieAsync(WebApplicationFactory<Program> host, string name, bool admin)
    {
        var response = await host.CreateClient(NoRedirects).GetAsync($"/_issue?name={name}&admin={admin}");
        var set = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("gannet=", StringComparison.Ordinal));
        return set.Split(';')[0];
    }

    private static async Task<HttpResponseMessage> WhoAmIAsync(WebApplicationFactory<Program> host, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/_whoami");
        request.Headers.Add("Cookie", cookie);
        return await host.CreateClient(NoRedirects).SendAsync(request);
    }

    [Fact]
    public async Task A_cookie_for_a_key_that_is_no_longer_configured_is_sent_to_sign_in()
    {
        var cookie = await CookieAsync(apiKey, "other", admin: false);
        Assert.Equal("other|False", await (await WhoAmIAsync(apiKey, cookie)).Content.ReadAsStringAsync());

        var removed = apiKey.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:ApiKeys:1:Name", "renamed"));
        var response = await WhoAmIAsync(removed, cookie);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/signin", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cookie_for_a_key_that_is_still_configured_keeps_working()
    {
        var cookie = await CookieAsync(apiKey, "dan", admin: true);
        var other = apiKey.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:ApiKeys:1:Name", "renamed"));
        Assert.Equal("dan|True", await (await WhoAmIAsync(other, cookie)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_name_removed_from_admins_loses_admin_on_the_next_request()
    {
        var cookie = await CookieAsync(apiKey, "dan", admin: true);
        Assert.Equal("dan|True", await (await WhoAmIAsync(apiKey, cookie)).Content.ReadAsStringAsync());

        var demoted = apiKey.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:Admins:0", "someone-else"));
        Assert.Equal("dan|False", await (await WhoAmIAsync(demoted, cookie)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_name_added_to_admins_gains_admin_on_the_next_request()
    {
        var cookie = await CookieAsync(apiKey, "other", admin: false);
        var promoted = apiKey.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:Admins:1", "other"));
        Assert.Equal("other|True", await (await WhoAmIAsync(promoted, cookie)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_oidc_cookie_loses_admin_when_the_owner_leaves_admins_and_gains_it_when_added()
    {
        var cookie = await CookieAsync(oidc, "dan@example.com", admin: true);
        Assert.Equal("dan@example.com|False", await (await WhoAmIAsync(oidc, cookie)).Content.ReadAsStringAsync());

        var promoted = oidc.WithWebHostBuilder(b => b.UseSetting("Gannet:Auth:Admins:1", "dan@example.com"));
        Assert.Equal("dan@example.com|True", await (await WhoAmIAsync(promoted, cookie)).Content.ReadAsStringAsync());

        var kept = await CookieAsync(oidc, "dan", admin: false);
        Assert.Equal("dan|True", await (await WhoAmIAsync(oidc, kept)).Content.ReadAsStringAsync());
    }
}
