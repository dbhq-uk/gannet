using System.CommandLine;
using Gannet.Core.Reports;
using Gannet.Research.Runs;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Cli.Commands;

internal static class ResearchCommand
{
    public static Command Create(CliApp app)
    {
        var question = new Argument<string>("question") { Description = "The question to research" };
        var model = new Option<string?>("--model") { Description = "Configured model for planning, searching and writing" };
        var fastModel = new Option<string?>("--fast-model") { Description = "Configured model for reading sources" };
        var search = new Option<string?>("--search") { Description = "Configured search service" };
        var readers = new Option<string[]>("--reader") { Description = "A reader to use; repeat to give an order" };
        var rounds = new Option<int?>("--rounds") { Description = "Follow-up search rounds, 0 to 3" };
        var style = new Option<string?>("--style") { Description = "Citation style: apa, mla, chicago or ieee" };
        var format = new Option<string>("--format") { Description = "Report format: md, html or txt", DefaultValueFactory = _ => "md" };
        var output = new Option<FileInfo?>("--out") { Description = "Write the report to this file instead of standard output" };
        var server = ServerOption.Create();

        var command = new Command("research", "Research a question and print the cited report")
        {
            question, model, fastModel, search, readers, rounds, style, format, output, server,
        };

        command.SetAction((parse, ct) =>
        {
            var input = new ResearchInput
            {
                Question = parse.GetValue(question) ?? string.Empty,
                Model = parse.GetValue(model),
                FastModel = parse.GetValue(fastModel),
                Search = parse.GetValue(search),
                Readers = parse.GetValue(readers) is { Length: > 0 } r ? r : null,
                Rounds = parse.GetValue(rounds),
                CitationStyle = parse.GetValue(style),
            };
            var target = new ReportTarget(parse.GetValue(format) ?? "md", parse.GetValue(output));
            return parse.GetValue(server) is { } url
                ? Remote.RemoteCommands.ResearchAsync(app, url, input, target, ct)
                : RunLocalAsync(app, input, target, ct);
        });

        return command;
    }

    private static Task<int> RunLocalAsync(CliApp app, ResearchInput input, ReportTarget target, CancellationToken ct) =>
        app.WithHostAsync(async services =>
        {
            ReportExporters.Get(target.Format); // a bad format is bad input before any work starts
            var request = services.GetRequiredService<RequestBuilder>().Build(input, Caller.Local.Owner);
            var runs = services.GetRequiredService<IRunService>();

            if (await runs.FindPreviousAsync(Caller.Local, request.Question, ct) is { } previous)
            {
                await app.Err.WriteLineAsync($"You asked this on {previous.CreatedAt:d MMM yyyy} (run {previous.Id}). Running it again; the earlier run is still there: gannet runs show {previous.Id}");
            }

            var record = await runs.StartAsync(request, ct);
            var printer = new ProgressPrinter(app.Err);
            try
            {
                await foreach (var e in runs.WatchAsync(record.Id, Caller.Local, ct))
                {
                    printer.Print(e);
                }
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C: stop the run through the service so it is saved as Cancelled, not left running.
                await runs.CancelAsync(record.Id, Caller.Local, CancellationToken.None);
                await app.Err.WriteLineAsync("Cancelled.");
                return ExitCodes.Stopped;
            }

            var final = await runs.GetAsync(record.Id, Caller.Local, CancellationToken.None)
                ?? throw new InvalidOperationException("The run disappeared.");
            return await ReportOutput.WriteAsync(app, final, target, ct);
        }, ct);
}
