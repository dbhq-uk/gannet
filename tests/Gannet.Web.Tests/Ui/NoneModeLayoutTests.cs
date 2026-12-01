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
    }

    [Fact]
    public void There_is_no_sign_out_and_no_name_in_none_mode()
    {
        var page = Render<NavMenu>();

        Assert.Empty(page.FindAll("form.signout"));
        Assert.DoesNotContain("local", page.Find(".rail-foot").TextContent, StringComparison.Ordinal);
    }
}
