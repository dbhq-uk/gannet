using Gannet.Core.Configuration;
using Gannet.Research.Prompts;
using Gannet.Research.Runs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Gannet.Research;

public static class ResearchServiceCollectionExtensions
{
    public static IServiceCollection AddGannetResearch(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton(sp => new PromptLibrary(sp.GetRequiredService<IOptions<GannetOptions>>().Value.PromptsDirectory));
        services.AddSingleton<RequestBuilder>();
        // One runner for the process, and so one checkpoint store: its index lock is per instance (Task 31 review).
        services.AddSingleton<ResearchRunner>();
        services.AddSingleton<RunService>();
        services.AddSingleton<IRunService>(sp => sp.GetRequiredService<RunService>());
        services.AddHostedService<RunHost>();

        // A deploy or host move sends SIGTERM; give running runs time to record that they were interrupted.
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(60));
        return services;
    }
}
