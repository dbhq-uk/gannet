using System.Security.Claims;
using Gannet.Core.Reports;
using Gannet.Research.Runs;

namespace Gannet.Web;

/// <summary>Downloads for signed-in UI users; independent of whether the REST API is switched on.</summary>
internal static class UiEndpoints
{
    public static void MapUiEndpoints(this WebApplication app) =>
        app.MapGet("/runs/{id}/export", async (string id, string? format, bool? download, ClaimsPrincipal user, IRunService runs, HttpContext http, CancellationToken ct) =>
        {
            // A run the caller may not see is exactly a missing run.
            var run = await runs.GetAsync(id, CallerFactory.From(user), ct);
            if (run?.ReportMarkdown is null)
            {
                return Results.NotFound();
            }

            IReportExporter exporter;
            try
            {
                exporter = ReportExporters.Get(format ?? "md");
            }
            catch (ArgumentException e)
            {
                return Results.BadRequest(ArgumentMessages.Of(e));
            }

            http.Response.Headers.XContentTypeOptions = "nosniff";
            var content = exporter.Export(run.ReportMarkdown, run.Question);
            return download == true
                ? Results.File(System.Text.Encoding.UTF8.GetBytes(content), exporter.ContentType, $"gannet-{run.Id}{exporter.FileExtension}")
                : Results.Text(content, exporter.ContentType);
        }).RequireAuthorization();
}
