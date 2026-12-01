namespace Gannet.Web;

/// <summary>The health check: anonymous, and it reveals nothing beyond that the host is up.</summary>
internal static class HostingCheckEndpoints
{
    public static void MapHostingCheck(this WebApplication app) =>
        app.MapGet("/healthz", () => Results.Text("{\"status\":\"ok\"}", "application/json")).AllowAnonymous();
}
