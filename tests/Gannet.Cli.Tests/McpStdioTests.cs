using System.Text.Json;
using Gannet.Cli;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Gannet.Cli.Tests;

public class McpStdioTests
{
    private static StdioClientTransport Transport(string storage) => new(new StdioClientTransportOptions
    {
        Name = "gannet",
        Command = "dotnet",

        // Run gannet under this test project's own runtime configuration and dependency list. The test project also
        // references the web host (for GannetFactory), so the ASP.NET framework supplies some assemblies that gannet.deps.json
        // alone expects to find beside gannet.dll.
        Arguments = ["exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "Gannet.Cli.Tests.runtimeconfig.json"), "--depsfile", Path.Combine(AppContext.BaseDirectory, "Gannet.Cli.Tests.deps.json"), typeof(CliApp).Assembly.Location, "mcp"],
        EnvironmentVariables = new Dictionary<string, string?> { ["Gannet__Storage__Path"] = storage },
    }, null);

    [Fact]
    public async Task Gannet_mcp_serves_the_tools_over_stdio()
    {
        var storage = Path.Combine(Path.GetTempPath(), "gannet-mcp-" + Guid.NewGuid().ToString("N"));
        await using var client = await McpClient.CreateAsync(Transport(storage));
        var tools = await client.ListToolsAsync();

        Assert.Equal(["get_research", "list_runs", "list_services", "start_research"], tools.Select(t => t.Name).Order());
    }

    [Fact]
    public async Task Over_stdio_the_caller_is_the_local_user()
    {
        var storage = Path.Combine(Path.GetTempPath(), "gannet-mcp-" + Guid.NewGuid().ToString("N"));
        await using var client = await McpClient.CreateAsync(Transport(storage));

        var runs = await client.CallToolAsync("list_runs", new Dictionary<string, object?>());
        Assert.False(runs.IsError ?? false, runs.Content.OfType<TextContentBlock>().First().Text);
        Assert.Empty(JsonDocument.Parse(runs.Content.OfType<TextContentBlock>().First().Text).RootElement.GetProperty("runs").EnumerateArray());

        var bad = await client.CallToolAsync("start_research", new Dictionary<string, object?> { ["question"] = "hi" });
        Assert.True(bad.IsError);
        Assert.EndsWith(": Ask a question of 3 to 2,000 characters.", bad.Content.OfType<TextContentBlock>().First().Text, StringComparison.Ordinal);
    }
}
