using Gannet.Core.Domain;
using Gannet.Core.Reports;
using Gannet.Core.Storage;

namespace Gannet.Cli;

internal sealed record ReportTarget(string Format, FileInfo? File);

internal static class ReportOutput
{
    public static async Task<int> WriteAsync(CliApp app, RunRecord run, ReportTarget target, CancellationToken ct)
    {
        if (run.Status != RunStatus.Completed || run.ReportMarkdown is null)
        {
            await app.Err.WriteLineAsync($"gannet: the run {run.Status.ToString().ToLowerInvariant()}{(run.Error is null ? "." : ": " + run.Error)}");
            return run.Status is RunStatus.Cancelled or RunStatus.Interrupted ? ExitCodes.Stopped : ExitCodes.Failed;
        }

        var exporter = ReportExporters.Get(target.Format);
        var content = exporter.Export(run.ReportMarkdown, run.Question);
        return await EmitAsync(app, content, target.File, ct);
    }

    public static async Task<int> EmitAsync(CliApp app, string content, FileInfo? file, CancellationToken ct)
    {
        if (file is null)
        {
            await app.Out.WriteAsync(content);
            return ExitCodes.Ok;
        }

        try
        {
            await File.WriteAllTextAsync(file.FullName, content, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await app.Err.WriteLineAsync($"gannet: could not write the report to {file.FullName}: {e.Message}");
            return ExitCodes.Failed;
        }

        await app.Err.WriteLineAsync($"Report written to {file.FullName}");
        return ExitCodes.Ok;
    }
}
