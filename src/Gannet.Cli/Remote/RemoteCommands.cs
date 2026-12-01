using System.Globalization;
using Gannet.Core.Domain;
using Gannet.Core.Reports;
using Gannet.Research.Runs;

namespace Gannet.Cli.Remote;

/// <summary>The research, runs and services commands against a running gannet.</summary>
internal static class RemoteCommands
{
    public static Task<int> ResearchAsync(CliApp app, Uri server, ResearchInput input, ReportTarget target, CancellationToken ct) =>
        app.WithServerAsync(server, async client =>
        {
            ReportExporters.Get(target.Format); // a bad format is bad input before any work starts
            var run = await client.StartAsync(new StartRunBody(input.Question, input.Model, input.FastModel, input.Search, input.Readers, input.Rounds, CitationStyle: input.CitationStyle), ct);
            if (run.AskedBefore is { } previous)
            {
                await app.Err.WriteLineAsync($"You asked this on {previous.CreatedAt:d MMM yyyy} (run {previous.Id}). Running it again; the earlier run is still there: gannet runs show {previous.Id}");
            }

            var printer = new ProgressPrinter(app.Err);
            try
            {
                await foreach (var e in client.EventsAsync(run.Id, ct))
                {
                    printer.Print(e);
                }
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C: stop the run on the server so it is saved as Cancelled, not left running.
                await client.CancelAsync(run.Id, CancellationToken.None);
                await app.Err.WriteLineAsync("Cancelled.");
                return ExitCodes.Stopped;
            }

            var final = await client.GetAsync(run.Id, ct) ?? throw new ArgumentException("The server has no such run.");
            return await ReportOrReasonAsync(app, client, final, target, ct);
        });

    public static Task<int> ListAsync(CliApp app, Uri server, bool all, CancellationToken ct) =>
        app.WithServerAsync(server, async client =>
        {
            foreach (var run in await client.ListAsync(all, ct))
            {
                await app.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{run.Id}  {run.Status.ToString().ToLowerInvariant(),-11}  {run.CreatedAt:yyyy-MM-dd HH:mm}  {run.Question}"));
            }

            return ExitCodes.Ok;
        });

    public static Task<int> ShowAsync(CliApp app, Uri server, string id, CancellationToken ct) =>
        app.WithServerAsync(server, async client =>
        {
            var run = await client.GetAsync(id, ct) ?? throw new ArgumentException("The server has no such run.");
            await app.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{run.Id}: {run.Status.ToString().ToLowerInvariant()}, started {run.CreatedAt:d MMM yyyy HH:mm}"));
            await app.Out.WriteLineAsync($"Question: {run.Question}");
            await app.Out.WriteLineAsync($"Models: {run.Settings.Model} / {run.Settings.FastModel ?? run.Settings.Model}; search {run.Settings.Search}; {run.Report?.References.Count ?? run.Progress?.Sources ?? 0} sources");
            if (run.Error is not null)
            {
                await app.Out.WriteLineAsync($"Reason: {run.Error}");
            }

            if (run.Report is not null)
            {
                await app.Out.WriteLineAsync();
                await app.Out.WriteAsync(run.Report.Markdown);
            }

            return ExitCodes.Ok;
        });

    public static Task<int> ExportAsync(CliApp app, Uri server, string id, ReportTarget target, CancellationToken ct) =>
        app.WithServerAsync(server, async client =>
        {
            ReportExporters.Get(target.Format);
            var run = await client.GetAsync(id, ct) ?? throw new ArgumentException("The server has no such run.");
            return await ReportOrReasonAsync(app, client, run, target, ct);
        });

    public static Task<int> ServicesAsync(CliApp app, Uri server, CancellationToken ct) =>
        app.WithServerAsync(server, async client =>
        {
            var services = await client.ServicesAsync(ct);
            await app.Out.WriteLineAsync("Models");
            foreach (var m in services.Models)
            {
                await app.Out.WriteLineAsync($"  {m.Name,-20} {m.Provider,-16} {m.Model}");
            }

            await app.Out.WriteLineAsync("Search services");
            foreach (var s in services.Search)
            {
                await app.Out.WriteLineAsync($"  {s.Name,-20} {s.DisplayName,-24} {s.Terms.Note}");
            }

            await app.Out.WriteLineAsync("Readers");
            foreach (var r in services.Readers)
            {
                await app.Out.WriteLineAsync($"  {r.Name,-20} {r.DisplayName,-24} {r.Terms.Note}");
            }

            return ExitCodes.Ok;
        });

    private static async Task<int> ReportOrReasonAsync(CliApp app, GannetApiClient client, RunDto run, ReportTarget target, CancellationToken ct)
    {
        if (run.Status != RunStatus.Completed || run.Report is null)
        {
            await app.Err.WriteLineAsync($"gannet: the run {run.Status.ToString().ToLowerInvariant()}{(run.Error is null ? "." : ": " + run.Error)}");
            return run.Status is RunStatus.Cancelled or RunStatus.Interrupted ? ExitCodes.Stopped : ExitCodes.Failed;
        }

        return await ReportOutput.EmitAsync(app, await client.ReportAsync(run.Id, target.Format, ct), target.File, ct);
    }
}
