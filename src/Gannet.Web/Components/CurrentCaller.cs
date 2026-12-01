using Gannet.Research.Runs;
using Microsoft.AspNetCore.Components.Authorization;

namespace Gannet.Web.Components;

/// <summary>The signed-in user as a Caller, for pages. It is the same <see cref="CallerFactory"/> the API uses, so both agree on who is asking.</summary>
public sealed class CurrentCaller(AuthenticationStateProvider auth)
{
    public async Task<Caller> GetAsync() => CallerFactory.From((await auth.GetAuthenticationStateAsync()).User);
}
