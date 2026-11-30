using System.CommandLine;
using Gannet.Cli.Commands;
using Gannet.Core.Services;
using Microsoft.Extensions.Hosting;

namespace Gannet.Cli;

public sealed class CliApp(TextWriter stdout, TextWriter stderr, Func<IHost> buildHost)
{
    internal TextWriter Out { get; } = stdout;

    internal TextWriter Err { get; } = stderr;

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var root = new RootCommand("gannet researches a question on the web and writes a report in which every claim is cited.");
        root.Subcommands.Add(ResearchCommand.Create(this));
        root.Subcommands.Add(RunsCommand.Create(this));
        root.Subcommands.Add(ServicesCommand.Create(this));
        root.Subcommands.Add(KeysCommand.Create(this));
        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = Out, Error = Err }, ct);
    }

    /// <summary>Starts the in-process host, runs the work, and turns bad input into exit code 2 with the reason.</summary>
    internal async Task<int> WithHostAsync(Func<IServiceProvider, Task<int>> work, CancellationToken ct)
    {
        using var host = buildHost();
        await host.StartAsync(ct);
        try
        {
            return await work(host.Services);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or ServiceException)
        {
            // ArgumentException appends "(Parameter 'x')" to its message, which is noise to a person at a terminal.
            var message = e is ArgumentException { ParamName: { } name } ? e.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal) : e.Message;
            await Err.WriteLineAsync("gannet: " + message);
            return ExitCodes.BadInput;
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }
}
