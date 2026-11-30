using Gannet.Core.Models;
using Gannet.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests;

/// <summary>The real web host over the scripted world, with settings per test class.</summary>
public sealed class GannetFactory(Dictionary<string, string?> settings) : WebApplicationFactory<Program>
{
    private readonly string storage = Path.Combine(Path.GetTempPath(), "gannet-web-" + Guid.NewGuid().ToString("N"));

    public ScriptedResearch World { get; } = new();

    public string StoragePath => storage;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Gannet:Storage:Path", storage);
        builder.UseSetting("Gannet:Budget:MaxRounds", "0");
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            ScriptedServices.Register(services, World, new ModelCapabilities(8192, false));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(storage))
        {
            Directory.Delete(storage, true);
        }
    }
}
