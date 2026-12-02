using Bunit;
using Bunit.TestDoubles;
using Gannet.Core.Configuration;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Runs;
using Gannet.TestSupport;
using Gannet.Web.Auth;
using Gannet.Web.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Gannet.Web.Tests.Ui;

/// <summary>A bUnit context with gannet's UI services over fakes, signed in as "dan".</summary>
public class UiTestContext : BunitContext
{
    public UiTestContext()
        : this(AuthMode.ApiKey)
    {
    }

    protected UiTestContext(AuthMode mode)
    {
        World = new ScriptedResearch();
        Catalog = new FakeServiceCatalog(World.Search, World.Reader);
        var models = new FakeChatClientFactory(World.Model, new ModelCapabilities(8192, false));
        Services.AddSingleton<IServiceCatalog>(Catalog);
        Services.AddSingleton<IChatClientFactory>(models);
        Services.AddSingleton(Options.Create(new GannetOptions()));
        Services.AddSingleton<RequestBuilder>();
        Services.AddSingleton<IRunService>(Runs);
        Services.AddSingleton<TimeProvider>(Time);
        Services.AddSingleton(new AuthOptions { Mode = mode });
        Services.AddScoped<CurrentCaller>();
        Auth = AddAuthorization();
        Auth.SetAuthorized("dan");
    }

    public ScriptedResearch World { get; }

    public FakeServiceCatalog Catalog { get; }

    public FakeRunService Runs { get; } = new();

    /// <summary>The clock the Run page throttles and replays by. Advance it; never sleep.</summary>
    public TimerWatchingClock Time { get; } = new();

    public BunitAuthorizationContext Auth { get; }
}
