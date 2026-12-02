using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gannet.Core.Security;
using Gannet.Research.Runs;
using Gannet.Web.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Gannet.Web.Tests.Auth;

public sealed partial class ApiKeyModeTests : IDisposable
{
    public const string DanKey = "gnt_testdankeytestdankeytestdankey12";
    public const string OtherKey = "gnt_testotherkeytestotherkeytestot12";

    public static Dictionary<string, string?> Settings() => new()
    {
        ["Gannet:Auth:Mode"] = "ApiKey",
        ["Gannet:Auth:ApiKeys:0:Name"] = "dan",
        ["Gannet:Auth:ApiKeys:0:Sha256"] = ApiKeys.Hash(DanKey),
        ["Gannet:Auth:ApiKeys:1:Name"] = "other",
        ["Gannet:Auth:ApiKeys:1:Sha256"] = ApiKeys.Hash(OtherKey),
        ["Gannet:Auth:Admins:0"] = "admin-person",
    };

    private readonly GannetFactory factory = new(Settings());

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task Api_without_a_key_is_401_not_a_redirect()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/services")).StatusCode);
    }

    [Fact]
    public async Task A_wrong_key_is_401_and_a_right_key_works_on_the_api()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "gnt_wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/services")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DanKey);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/services")).StatusCode);
    }

    [Fact]
    public async Task The_key_name_becomes_the_owner()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DanKey);
        var created = await client.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?" });
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("dan", json.RootElement.GetProperty("owner").GetString());
    }

    [Fact]
    public async Task A_wrong_key_is_401_and_a_right_key_works_anywhere()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "gnt_wrong");
        var refused = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.DoesNotContain("gnt_wrong", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DanKey);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData("/api/_probe")]
    [InlineData("/mcp/_probe")]
    public async Task Api_and_mcp_without_a_key_are_401_never_a_redirect_and_with_a_key_are_200(string path)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anonymous = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Null(anonymous.Headers.Location);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "gnt_wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DanKey);
        var ok = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("dan", await ok.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("bearer")]
    [InlineData("BEARER")]
    public async Task The_bearer_scheme_name_is_case_insensitive(string scheme)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(scheme, DanKey);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/_probe")).StatusCode);
    }

    [Theory]
    [InlineData("/runs/abc", "/runs/abc")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    public async Task Sign_in_only_returns_to_a_local_path(string returnUrl, string expected)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostSignInAsync(client, DanKey, returnUrl);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(new Uri("http://localhost" + expected).AbsoluteUri, response.Headers.Location!.AbsoluteUri);
    }

    /// <summary>The value is put in the query as it is, so the server decodes it once (and twice for the double-encoded form).</summary>
    [Theory]
    [InlineData("%2F%2Fevil.example")]
    [InlineData("%5Cevil.example")]
    [InlineData("%2F%5Cevil.example")]
    [InlineData("%252F%252Fevil.example")]
    [InlineData("%252F%255Cevil.example")]
    public async Task Sign_in_refuses_an_encoded_return_url_that_is_not_a_local_path(string encoded)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostSignInAsync(client, DanKey, encoded, alreadyEncoded: true);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("http://localhost/", response.Headers.Location!.AbsoluteUri);
    }

    [Fact]
    public async Task The_cookie_is_http_only_and_same_site_lax_and_not_secure_on_plain_http()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostSignInAsync(client, DanKey);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("gannet=", StringComparison.Ordinal));
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie.Replace("samesite", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_ui_sends_a_browser_to_sign_in_and_health_stays_open()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/signin", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
        var health = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("{\"status\":\"ok\"}", await health.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/signin")).StatusCode);
    }

    [Fact]
    public async Task It_starts_and_serves_from_another_address()
    {
        var remote = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse("100.64.0.1")))));
        var client = remote.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/signin")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DanKey);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_with_a_key_sets_a_cookie_that_holds_no_key_and_no_name()
    {
        // A long, distinctive owner name: a short one such as "dan" can appear in base64url by chance.
        const string owner = "Owner7Kq2Xv9Lm4Pz8Rt3Wb6Yc1Nd5";
        const string ownerKey = "gnt_testownerkeytestownerkeytestow12";
        using var ownerFactory = new GannetFactory(new Dictionary<string, string?>
        {
            ["Gannet:Auth:Mode"] = "ApiKey",
            ["Gannet:Auth:ApiKeys:0:Name"] = owner,
            ["Gannet:Auth:ApiKeys:0:Sha256"] = ApiKeys.Hash(ownerKey),
        });
        var client = ownerFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostSignInAsync(client, ownerKey);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("gannet=", StringComparison.Ordinal));
        var value = cookie["gannet=".Length..].Split(';')[0];
        Assert.DoesNotContain(ownerKey, value, StringComparison.Ordinal);
        Assert.DoesNotContain(owner, value, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.ToLowerInvariant(), value, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);

        client.DefaultRequestHeaders.Add("Cookie", "gannet=" + value);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_with_a_wrong_key_is_refused_and_the_key_is_not_echoed()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostSignInAsync(client, "gnt_wrongwrongwrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("gannet=", string.Join(';', response.Headers.TryGetValues("Set-Cookie", out var c) ? c : []), StringComparison.Ordinal);
        Assert.DoesNotContain("gnt_wrongwrongwrong", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public void Data_protection_keys_live_under_the_storage_path()
    {
        var options = factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var repository = Assert.IsType<FileSystemXmlRepository>(options.XmlRepository);
        Assert.Equal(Path.Combine(factory.StoragePath, "keys"), repository.Directory.FullName.TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Admin_status_comes_from_the_admins_list_and_the_key_name_is_the_owner()
    {
        var auth = factory.Services.GetRequiredService<AuthOptions>();
        Assert.True(auth.IsAdmin("admin-person"));
        Assert.False(auth.IsAdmin("dan"));

        var caller = CallerFactory.From(Principals.For("dan", false, "test"));
        Assert.Equal(new Caller("dan", false), caller);
        Assert.Equal(new Caller("admin-person", true), CallerFactory.From(Principals.For("admin-person", true, "test")));
        Assert.Same(Caller.Local, CallerFactory.From(null));
        Assert.Throws<SignedOutCallerException>(() => CallerFactory.From(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Throws<SignedOutCallerException>(() => CallerFactory.From(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "dan")]))));
    }

    [Fact]
    public void A_mode_without_its_settings_stops_the_host()
    {
        Assert.Throws<InvalidOperationException>(() => new AuthOptions { Mode = AuthMode.ApiKey }.Validate());
        Assert.Throws<InvalidOperationException>(() => new AuthOptions { Mode = AuthMode.Oidc }.Validate());
        new AuthOptions { Mode = AuthMode.Oidc, Oidc = new OidcSettings { Authority = "https://id.example", ClientId = "gannet" } }.Validate();
    }

    private static readonly string GoodHash = ApiKeys.Hash(DanKey);

    private static AuthOptions Keys(params (string Name, string Sha256)[] keys) =>
        new() { Mode = AuthMode.ApiKey, ApiKeys = [.. keys.Select(k => new ApiKeyEntry { Name = k.Name, Sha256 = k.Sha256 })] };

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("local")]
    [InlineData("LOCAL")]
    public void A_blank_or_local_key_name_is_refused(string name)
    {
        Assert.Throws<InvalidOperationException>(() => Keys((name, GoodHash)).Validate());
    }

    [Fact]
    public void A_duplicate_key_name_is_refused_whatever_its_case()
    {
        Assert.Throws<InvalidOperationException>(() => Keys(("dan", GoodHash), ("Dan", ApiKeys.Hash(OtherKey))).Validate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    public void A_hash_that_is_not_64_hex_characters_is_refused(string hash)
    {
        Assert.Throws<InvalidOperationException>(() => Keys(("dan", hash)).Validate());
    }

    [Fact]
    public void Good_keys_pass()
    {
        Keys(("dan", GoodHash), ("other", ApiKeys.Hash(OtherKey).ToUpperInvariant())).Validate();
    }

    internal static async Task<HttpResponseMessage> PostSignInAsync(HttpClient client, string key, string? returnUrl = null, bool alreadyEncoded = false)
    {
        var url = returnUrl is null ? "/signin" : "/signin?ReturnUrl=" + (alreadyEncoded ? returnUrl : Uri.EscapeDataString(returnUrl));
        var page = await client.GetAsync(url);
        var html = await page.Content.ReadAsStringAsync();
        var cookies = page.Headers.TryGetValues("Set-Cookie", out var set) ? set.Select(s => s.Split(';')[0]) : [];
        var fields = new Dictionary<string, string> { ["Key"] = key };
        foreach (Match input in HiddenInput().Matches(html))
        {
            fields[input.Groups["name"].Value] = WebUtility.HtmlDecode(input.Groups["value"].Value);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", string.Join("; ", cookies));
        return await client.SendAsync(request);
    }

    [GeneratedRegex("<input[^>]*type=\"hidden\"[^>]*name=\"(?<name>[^\"]+)\"[^>]*value=\"(?<value>[^\"]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenInput();
}
