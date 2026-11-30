using Gannet.Core.Models;
using Gannet.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DiDescriptor = Microsoft.Extensions.DependencyInjection.ServiceDescriptor;

namespace Gannet.TestSupport;

public static class ScriptedServices
{
    /// <summary>Replaces the real model factory and service catalogue with fakes over the scripted world.</summary>
    public static IServiceCollection Register(IServiceCollection services, ScriptedResearch world, ModelCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(world);
        services.Replace(DiDescriptor.Singleton<IChatClientFactory>(new FakeChatClientFactory(world.Model, capabilities)));
        services.Replace(DiDescriptor.Singleton<IServiceCatalog>(new FakeServiceCatalog(world.Search, world.Reader)));
        return services;
    }
}
