using Bunit;
using Gannet.Web.Auth;
using Gannet.Web.Components.Layout;

namespace Gannet.Web.Tests.Ui;

public class NoneModeLayoutTests : UiTestContext
{
    public NoneModeLayoutTests()
        : base(AuthMode.None)
    {
        Auth.SetAuthorized("local");
        Auth.SetRoles("admin");
    }

    [Fact]
    public void The_local_admin_sees_the_check_buttons_on_the_services_page()
    {
        var page = Render<Gannet.Web.Components.Pages.Services>();

        Assert.NotEmpty(page.FindAll("button.check"));
    }

    [Fact]
    public void There_is_no_sign_out_and_no_name_in_none_mode()
    {
        var page = Render<NavMenu>();

        Assert.Empty(page.FindAll("form.signout"));
        Assert.DoesNotContain("local", page.Find(".rail-foot").TextContent, StringComparison.Ordinal);
    }
}
