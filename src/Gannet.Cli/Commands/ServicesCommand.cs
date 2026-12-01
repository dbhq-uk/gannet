using System.CommandLine;
using Gannet.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Cli.Commands;

internal static class ServicesCommand
{
    public static Command Create(CliApp app)
    {
        var command = new Command("services", "List the configured models, search services and readers");
        var server = ServerOption.Create();
        command.Options.Add(server);
        command.SetAction((parse, ct) => parse.GetValue(server) is { } url ? Remote.RemoteCommands.ServicesAsync(app, url, ct) : app.WithHostAsync(async services =>
        {
            var catalog = services.GetRequiredService<IServiceCatalog>();
            await app.Out.WriteLineAsync("Models");
            foreach (var m in catalog.Models)
            {
                await app.Out.WriteLineAsync($"  {m.Name,-20} {m.Provider,-16} {m.Model}");
            }

            await app.Out.WriteLineAsync("Search services");
            foreach (var s in catalog.SearchServices)
            {
                await app.Out.WriteLineAsync($"  {s.Name,-20} {s.DisplayName,-24} {s.Terms.Note}");
            }

            await app.Out.WriteLineAsync("Readers");
            foreach (var r in catalog.Readers)
            {
                await app.Out.WriteLineAsync($"  {r.Name,-20} {r.DisplayName,-24} {r.Terms.Note}");
            }

            return ExitCodes.Ok;
        }, ct));
        return command;
    }
}
