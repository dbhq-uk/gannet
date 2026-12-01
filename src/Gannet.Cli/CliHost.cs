using Gannet.Core;
using Gannet.Core.Configuration;
using Gannet.Core.Json;
using Gannet.Providers;
using Gannet.Research;
using Gannet.Research.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Gannet.Cli;

/// <summary>The in-process gannet the CLI drives: the same core, providers and run service as the web host.</summary>
public static class CliHost
{
    public static HostApplicationBuilder CreateBuilder(Action<IConfigurationBuilder>? configure = null, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = Directory.GetCurrentDirectory() });
        builder.Configuration.AddJsonFile("gannet.json", optional: true);
        builder.Configuration.AddUserSecrets(typeof(CliHost).Assembly, optional: true);
        builder.Configuration.AddEnvironmentVariables();
        configure?.Invoke(builder.Configuration);

        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddGannetCore(builder.Configuration);
        builder.Services.AddGannetProviders(builder.Configuration);
        builder.Services.AddGannetResearch(builder.Configuration);
        builder.Services.PostConfigure<GannetOptions>(o => o.Runs.ResumeOnStart = false);
        services?.Invoke(builder.Services);
        return builder;
    }

    public static IHost Build(Action<IConfigurationBuilder>? configure = null, Action<IServiceCollection>? services = null) =>
        CreateBuilder(configure, services).Build();

    /// <summary>gannet's MCP tools over stdio. Standard output carries only the protocol; logs go to standard error.</summary>
    public static IHost BuildMcp()
    {
        var builder = CreateBuilder();
        builder.Services.AddSingleton<IMcpTransport, StdioMcpTransport>();
        builder.Services.AddMcpServer()
            .WithStdioServerTransport()
            .WithTools<GannetMcpTools>(GannetJson.CreateOptions());
        return builder.Build();
    }
}
