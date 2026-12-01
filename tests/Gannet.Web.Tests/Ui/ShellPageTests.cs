using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Gannet.Web.Tests.Auth;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Gannet.Web.Tests.Ui;

/// <summary>The real host serving the real layout: a Bearer key signs a request in without a cookie.</summary>
public sealed class ShellPageTests : IDisposable
{
    private readonly GannetFactory factory = new(ApiKeyModeTests.Settings());

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task The_start_page_is_the_dark_console_with_the_rail_and_a_sign_out_form()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKeyModeTests.DanKey);

        var html = await client.GetStringAsync("/");

        Assert.Contains("data-bs-theme=\"dark\"", html, StringComparison.Ordinal);
        Assert.Contains("lib/tabler/tabler.min", html, StringComparison.Ordinal);
        Assert.Contains("What do you want to find out", html, StringComparison.Ordinal);
        Assert.Contains("action=\"/signout\"", html, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_in_page_has_no_navigation()
    {
        var html = await factory.CreateClient().GetStringAsync("/signin");

        Assert.Contains("Sign in to gannet", html, StringComparison.Ordinal);
        Assert.DoesNotContain("site-nav", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_signed_out_visitor_gets_every_asset_the_sign_in_page_links_and_nothing_else_opens()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await client.GetStringAsync("/signin");

        var assets = Regex.Matches(html, "<(?:link[^>]*?href|script[^>]*?src)=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .Where(u => !u.StartsWith("_framework/", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(assets, a => a.StartsWith("app.", StringComparison.Ordinal) && a.EndsWith(".css", StringComparison.Ordinal));
        Assert.Contains(assets, a => a.Contains("tabler.min.", StringComparison.Ordinal) && a.EndsWith(".js", StringComparison.Ordinal));
        Assert.Contains(assets, a => a.Contains("tabler-icons.min.", StringComparison.Ordinal));

        foreach (var asset in assets)
        {
            var response = await client.GetAsync("/" + asset);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{asset} answered {(int)response.StatusCode}");
            var type = response.Content.Headers.ContentType?.MediaType;
            Assert.True(type is "text/css" or "text/javascript" or "application/javascript" or "image/svg+xml", $"{asset} is {type}");
        }

        var css = await client.GetStringAsync("/" + assets.First(a => a.StartsWith("app.", StringComparison.Ordinal)));
        var fonts = Regex.Matches(css, @"url\(""(lib/fonts/[^""]+\.woff2)""\)").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(fonts);
        foreach (var font in fonts)
        {
            var response = await client.GetAsync("/" + font);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{font} answered {(int)response.StatusCode}");
            Assert.Equal("font/woff2", response.Content.Headers.ContentType?.MediaType);
        }

        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/signin", page.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/services")).StatusCode);
    }
}
