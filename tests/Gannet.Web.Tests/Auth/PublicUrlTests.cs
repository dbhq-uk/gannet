using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Gannet.Web.Tests.Auth;

/// <summary>Behind a TLS-terminating proxy the request looks like http. Gannet:PublicUrl says what the browser really used.</summary>
public sealed class PublicUrlTests : IDisposable
{
    private static readonly WebApplicationFactoryClientOptions NoRedirects = new() { AllowAutoRedirect = false };

    private readonly List<IDisposable> hosts = [];

    public void Dispose()
    {
        foreach (var host in hosts)
        {
            host.Dispose();
        }
    }

    private GannetFactory ApiKey(string? publicUrl)
    {
        var settings = ApiKeyModeTests.Settings();
        if (publicUrl is not null)
        {
            settings["Gannet:PublicUrl"] = publicUrl;
        }

        var factory = new GannetFactory(settings);
        hosts.Add(factory);
        return factory;
    }

    private WebApplicationFactory<Program> Oidc(string? publicUrl)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Gannet:Auth:Mode"] = "Oidc",
            ["Gannet:Auth:Oidc:Authority"] = "https://id.example",
            ["Gannet:Auth:Oidc:ClientId"] = "gannet",
        };
        if (publicUrl is not null)
        {
            settings["Gannet:PublicUrl"] = publicUrl;
        }

        var factory = new GannetFactory(settings).WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                    new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://id.example/authorize", TokenEndpoint = "https://id.example/token", Issuer = "https://id.example" }))));
        hosts.Add(factory);
        return factory;
    }

    private static async Task<string> SignInCookieAsync(HttpClient client)
    {
        var response = await ApiKeyModeTests.PostSignInAsync(client, ApiKeyModeTests.DanKey);
        return Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("gannet=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://gannet.example.com", true)]
    [InlineData("HTTPS://gannet.example.com/", true)]
    [InlineData("http://100.119.115.1:8080", false)]
    [InlineData(null, false)]
    public async Task The_cookie_is_secure_when_the_public_address_is_https_even_though_the_request_is_http(string? publicUrl, bool secure)
    {
        var cookie = await SignInCookieAsync(ApiKey(publicUrl).CreateClient(NoRedirects));

        Assert.Equal(secure, cookie.Split(';').Any(p => string.Equals(p.Trim(), "secure", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }

    private static string RedirectUri(HttpResponseMessage challenge)
    {
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var query = challenge.Headers.Location!.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        return query["redirect_uri"];
    }

    [Fact]
    public async Task The_oidc_redirect_uri_is_built_from_the_https_public_address()
    {
        var challenge = await Oidc("https://gannet.example.com/").CreateClient(NoRedirects).GetAsync("/");
        Assert.Equal("https://gannet.example.com/signin-oidc", RedirectUri(challenge));
    }

    [Fact]
    public async Task The_oidc_redirect_uri_follows_the_request_when_there_is_no_public_address()
    {
        var challenge = await Oidc(null).CreateClient(NoRedirects).GetAsync("/");
        Assert.Equal("http://localhost/signin-oidc", RedirectUri(challenge));
    }

    [Fact]
    public async Task The_oidc_redirect_uri_follows_the_request_when_the_public_address_is_plain_http()
    {
        var challenge = await Oidc("http://100.119.115.1:8080").CreateClient(NoRedirects).GetAsync("/");
        Assert.Equal("http://localhost/signin-oidc", RedirectUri(challenge));
    }

    [Fact]
    public async Task The_oidc_challenge_cookies_are_secure_behind_https()
    {
        var challenge = await Oidc("https://gannet.example.com").CreateClient(NoRedirects).GetAsync("/");
        var cookies = challenge.Headers.GetValues("Set-Cookie").ToList();
        Assert.NotEmpty(cookies);
        Assert.All(cookies, c => Assert.Contains("secure", c, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_code_exchange_uses_the_same_https_redirect_uri()
    {
        var options = Oidc("https://gannet.example.com").Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        var context = new Microsoft.AspNetCore.Authentication.OpenIdConnect.AuthorizationCodeReceivedContext(
            new DefaultHttpContext(),
            new Microsoft.AspNetCore.Authentication.AuthenticationScheme(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler)),
            options,
            new Microsoft.AspNetCore.Authentication.AuthenticationProperties())
        {
            TokenEndpointRequest = new OpenIdConnectMessage { RedirectUri = "http://localhost/signin-oidc" },
        };

        await options.Events.AuthorizationCodeReceived(context);

        Assert.Equal("https://gannet.example.com/signin-oidc", context.TokenEndpointRequest!.RedirectUri);
    }
}
