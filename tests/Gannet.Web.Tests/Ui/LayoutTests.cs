using Bunit;
using Bunit.TestDoubles;
using Gannet.Web.Components.Layout;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests.Ui;

public class LayoutTests : UiTestContext
{
    [Fact]
    public void The_nav_links_to_the_three_pages()
    {
        var page = Render<NavMenu>();

        var links = page.FindAll("nav a.nav-i").Select(a => a.GetAttribute("href")).ToList();
        Assert.Equal(["/", "/runs", "/services"], links);
    }

    [Fact]
    public void The_current_page_is_marked_for_assistive_technology()
    {
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo("/runs");

        var page = Render<NavMenu>();

        var current = Assert.Single(page.FindAll("a[aria-current=page]"));
        Assert.Equal("/runs", current.GetAttribute("href"));
    }

    [Fact]
    public void Outside_none_mode_the_name_and_a_sign_out_form_show()
    {
        var page = Render<NavMenu>();

        Assert.Contains("dan", page.Find(".rail-foot .signed-in").TextContent, StringComparison.Ordinal);
        var form = page.Find("form.signout");
        Assert.Equal("post", form.GetAttribute("method"));
        Assert.Equal("/signout", form.GetAttribute("action"));
        Assert.NotNull(form.QuerySelector("button[type=submit]"));
    }

    [Fact]
    public void The_layout_has_a_skip_link_a_main_landmark_and_the_body()
    {
        var page = Render<MainLayout>(p => p.Add(l => l.Body, "<p id=\"inside\">hello</p>"));

        Assert.Equal("#main", page.Find("a.skip-link").GetAttribute("href"));
        Assert.Equal("hello", page.Find("main#main #inside").TextContent);
        Assert.Contains("keys stay on the server", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void The_menu_button_opens_the_narrow_menu_and_a_navigation_closes_it()
    {
        var page = Render<MainLayout>(p => p.Add(l => l.Body, "<p>x</p>"));
        Assert.DoesNotContain("show", page.Find("#menu").ClassList);
        Assert.Equal("false", page.Find("button.menu-btn").GetAttribute("aria-expanded"));

        page.Find("button.menu-btn").Click();
        Assert.Contains("show", page.Find("#menu").ClassList);
        Assert.Equal("true", page.Find("button.menu-btn").GetAttribute("aria-expanded"));

        Services.GetRequiredService<BunitNavigationManager>().NavigateTo("/runs");
        page.WaitForAssertion(() => Assert.DoesNotContain("show", page.Find("#menu").ClassList));
    }
}
