using System.Net.Http.Headers;
using Gannet.Web.Tests.Auth;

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
    public async Task The_vendored_files_the_pages_link_are_served()
    {
        var client = factory.CreateClient();

        foreach (var path in new[] { "/lib/tabler/tabler.min.css", "/lib/tabler-icons/tabler-icons.min.css", "/lib/fonts/geist-sans/geist-sans-latin-400-normal.woff2", "/app.css", "/img/lockup-white.svg" })
        {
            Assert.True((await client.GetAsync(path)).IsSuccessStatusCode, path);
        }
    }
}
