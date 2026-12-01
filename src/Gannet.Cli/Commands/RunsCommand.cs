using System.CommandLine;
using System.Globalization;
using Gannet.Research.Runs;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Cli.Commands;

internal static class RunsCommand
{
    public static Command Create(CliApp app)
    {
        var listServer = ServerOption.Create();
        var all = new Option<bool>("--all") { Description = "Every user's runs (admins only)" };
        var list = new Command("list", "List runs, newest first") { all, listServer };
        list.SetAction((parse, ct) => parse.GetValue(listServer) is { } url ? Remote.RemoteCommands.ListAsync(app, url, parse.GetValue(all), ct) : app.WithHostAsync(async services =>
        {
            foreach (var run in await services.GetRequiredService<IRunService>().ListAsync(Caller.Local, parse.GetValue(all), ct))
            {
                await app.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{run.Id}  {run.Status.ToString().ToLowerInvariant(),-11}  {run.CreatedAt:yyyy-MM-dd HH:mm}  {run.Question}"));
            }

            return ExitCodes.Ok;
        }, ct));

        var showId = new Argument<string>("id") { Description = "Run ID, like r_7k2m9x4q1p3a" };
        var showServer = ServerOption.Create();
        var show = new Command("show", "Show a run and its report") { showId, showServer };
        show.SetAction((parse, ct) => parse.GetValue(showServer) is { } url ? Remote.RemoteCommands.ShowAsync(app, url, parse.GetValue(showId)!, ct) : app.WithHostAsync(async services =>
        {
            var run = await services.GetRequiredService<IRunService>().GetAsync(parse.GetValue(showId)!, Caller.Local, ct)
                ?? throw new ArgumentException($"There is no run '{parse.GetValue(showId)}'.");
            await app.Out.WriteLineAsync($"{run.Id}: {run.Status.ToString().ToLowerInvariant()}, started {run.CreatedAt:d MMM yyyy HH:mm}");
            await app.Out.WriteLineAsync($"Question: {run.Question}");
            await app.Out.WriteLineAsync($"Models: {run.Request.MainModel} / {run.Request.FastModel ?? run.Request.MainModel}; search {run.Request.Search}; {run.Sources.Count} sources");
            if (run.Error is not null)
            {
                await app.Out.WriteLineAsync($"Reason: {run.Error}");
            }

            if (run.ReportMarkdown is not null)
            {
                await app.Out.WriteLineAsync();
                await app.Out.WriteAsync(run.ReportMarkdown);
            }

            return ExitCodes.Ok;
        }, ct));

        var exportId = new Argument<string>("id") { Description = "Run ID" };
        var format = new Option<string>("--format") { Description = "md, html or txt", DefaultValueFactory = _ => "md" };
        var output = new Option<FileInfo?>("--out") { Description = "Write to this file instead of standard output" };
        var exportServer = ServerOption.Create();
        var export = new Command("export", "Export a finished run's report") { exportId, format, output, exportServer };
        export.SetAction((parse, ct) => parse.GetValue(exportServer) is { } url ? Remote.RemoteCommands.ExportAsync(app, url, parse.GetValue(exportId)!, new ReportTarget(parse.GetValue(format) ?? "md", parse.GetValue(output)), ct) : app.WithHostAsync(async services =>
        {
            var run = await services.GetRequiredService<IRunService>().GetAsync(parse.GetValue(exportId)!, Caller.Local, ct)
                ?? throw new ArgumentException($"There is no run '{parse.GetValue(exportId)}'.");
            return await ReportOutput.WriteAsync(app, run, new ReportTarget(parse.GetValue(format) ?? "md", parse.GetValue(output)), ct);
        }, ct));

        return new Command("runs", "Past and current runs") { list, show, export };
    }
}
