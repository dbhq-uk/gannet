using System.CommandLine;
using Gannet.Cli.Commands;
using Gannet.Core.Services;
using Gannet.Research.Runs;
using Microsoft.Extensions.Hosting;

namespace Gannet.Cli;

public sealed class CliApp(TextWriter stdout, TextWriter stderr, Func<IHost> buildHost, Func<Uri, HttpClient>? serverClient = null)
{
    internal TextWriter Out { get; } = stdout;

    internal TextWriter Err { get; } = stderr;

    /// <summary>How long Ctrl+C waits for the server to confirm the cancel. Tests set it small.</summary>
    internal TimeSpan CancelBound { get; init; } = TimeSpan.FromSeconds(10);

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var root = new RootCommand("gannet researches a question on the web and writes a report in which every claim is cited.");
        root.Subcommands.Add(ResearchCommand.Create(this));
        root.Subcommands.Add(RunsCommand.Create(this));
        root.Subcommands.Add(ServicesCommand.Create(this));
        root.Subcommands.Add(KeysCommand.Create(this));
        root.Subcommands.Add(McpCommand.Create());
        var parsed = root.Parse(args);

        // On a parse error the usage text is part of the complaint, so it goes to standard error with the message. Standard output stays
        // for the command's result, and a script piping it never reads usage text as if it were one. The exit code is System.CommandLine's 1.
        return await parsed.InvokeAsync(new InvocationConfiguration { Output = parsed.Errors.Count > 0 ? Err : Out, Error = Err }, ct);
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
            var message = e is ArgumentException argument ? ArgumentMessages.Of(argument) : e.Message;
            await Err.WriteLineAsync("gannet: " + message);
            return ExitCodes.BadInput;
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Runs the work against a running gannet, and turns bad input and a refusal into exit code 2 with the reason.</summary>
    internal async Task<int> WithServerAsync(Uri server, Func<Remote.GannetApiClient, Task<int>> work)
    {
        using var http = serverClient?.Invoke(server) ?? Remote.GannetApiClient.CreateHttpClient(server);
        try
        {
            return await work(new Remote.GannetApiClient(http));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            var message = e is ArgumentException argument ? ArgumentMessages.Of(argument) : e.Message;
            await Err.WriteLineAsync("gannet: " + message);
            return ExitCodes.BadInput;
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status)
        {
            await Err.WriteLineAsync($"gannet: the server answered {(int)status} {status}.");
            return ExitCodes.Failed;
        }
        catch (HttpRequestException e)
        {
            await Err.WriteLineAsync($"gannet: could not reach {server}: {e.Message}");
            return ExitCodes.Failed;
        }
        catch (OperationCanceledException)
        {
            await Err.WriteLineAsync("Cancelled.");
            return ExitCodes.Stopped;
        }
    }
}
