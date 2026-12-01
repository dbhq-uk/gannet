using Bunit.TestDoubles;
using Gannet.Research.Runs;
using Gannet.Web.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests.Ui;

public class CurrentCallerTests : UiTestContext
{
    [Fact]
    public async Task A_signed_in_user_is_a_caller_with_their_name()
    {
        var caller = await Services.GetRequiredService<CurrentCaller>().GetAsync();

        Assert.Equal(new Caller("dan", false), caller);
    }

    [Fact]
    public async Task An_admin_role_makes_an_admin_caller()
    {
        Auth.SetAuthorized("root");
        Auth.SetRoles("admin");

        var caller = await Services.GetRequiredService<CurrentCaller>().GetAsync();

        Assert.Equal(new Caller("root", true), caller);
    }

    [Fact]
    public async Task It_matches_what_the_api_builds_for_the_same_user()
    {
        Auth.SetAuthorized("Dan");
        var user = (await Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User;

        Assert.Equal(CallerFactory.From(user), await Services.GetRequiredService<CurrentCaller>().GetAsync());
    }

    [Fact]
    public async Task A_user_who_is_not_signed_in_is_refused_never_the_local_admin()
    {
        Auth.SetNotAuthorized();

        await Assert.ThrowsAsync<SignedOutCallerException>(() => Services.GetRequiredService<CurrentCaller>().GetAsync());
    }
}
