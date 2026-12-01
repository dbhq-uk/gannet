using System.CommandLine;
using Microsoft.Extensions.Hosting;

namespace Gannet.Cli.Commands;

internal static class McpCommand
{
    public static Command Create()
    {
        var command = new Command("mcp", "Serve gannet's tools to an MCP client (such as Claude Code) over standard input and output");
        command.SetAction(async (_, ct) =>
        {
            using var host = CliHost.BuildMcp();
            await host.RunAsync(ct);
            return ExitCodes.Ok;
        });
        return command;
    }
}
