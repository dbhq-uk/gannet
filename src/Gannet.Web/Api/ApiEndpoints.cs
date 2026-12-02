using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gannet.Core.Configuration;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Reports;
using Gannet.Core.Services;
using Gannet.Research.Runs;
using Microsoft.Extensions.Options;

namespace Gannet.Web.Api;

/// <summary>Turns "the request is not signed in" from <see cref="CallerFactory"/> into a 401, once, for every API route.</summary>
public sealed class SignedInFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (SignedOutCallerException)
        {
            return Results.Unauthorized();
        }
    }
}

public static class ApiEndpoints
{
    private const int MaxWaitSeconds = 60;
    private const int MaxBodyBytes = 64 * 1024;

    public static void MapGannetApi(this WebApplication app, EndpointOptions endpoints)
    {
        var api = app.MapGroup("/api").RequireAuthorization().AddEndpointFilter<SignedInFilter>();

        api.MapPost("/runs", async (ClaimsPrincipal user, RequestBuilder requests, IRunService runs, HttpContext http, IOptions<GannetOptions> options, CancellationToken ct) =>
        {
            var caller = CallerFactory.From(user);
            var (body, refusal) = await ReadBodyAsync(http.Request, ct);
            if (body is null)
            {
                return refusal!;
            }

            ResearchRequest request;
            try
            {
                request = requests.Build(body.ToInput(), caller.Owner);
            }
            catch (ArgumentException e)
            {
                return Problem(ArgumentMessages.Of(e));
            }

            var previous = await runs.FindPreviousAsync(caller, request.Question, ct);
            var record = await runs.StartAsync(request, ct);
            var dto = RunDtos.From(record, null, BaseUrl(http, options), endpoints.Ui, previous);
            if (dto.Links is { } links)
            {
                http.Response.Headers.Location = links.Self;
            }

            return Results.Json(dto, GannetJson.Options, statusCode: StatusCodes.Status201Created);
        }).Accepts<StartRunBody>("application/json");

        api.MapGet("/runs", async (bool? all, ClaimsPrincipal user, IRunService runs, CancellationToken ct) =>
            Results.Json((await runs.ListAsync(CallerFactory.From(user), all ?? false, ct)).Select(RunDtos.Summary), GannetJson.Options));

        api.MapGet("/runs/{id}", async (string id, int? wait, ClaimsPrincipal user, IRunService runs, HttpContext http, IOptions<GannetOptions> options, CancellationToken ct) =>
        {
            var caller = CallerFactory.From(user);
            var view = await runs.WaitAsync(id, caller, TimeSpan.FromSeconds(Math.Clamp(wait ?? 0, 0, MaxWaitSeconds)), ct);
            return view is null
                ? Results.NotFound()
                : Results.Json(RunDtos.From(view.Run, view.Progress, BaseUrl(http, options), endpoints.Ui), GannetJson.Options);
        });

        api.MapGet("/runs/{id}/events", async (string id, ClaimsPrincipal user, IRunService runs, CancellationToken ct) =>
        {
            var caller = CallerFactory.From(user);
            return await runs.GetAsync(id, caller, ct) is null
                ? Results.NotFound()
                : TypedResults.ServerSentEvents(Stream(runs.WatchAsync(id, caller, ct)));
        });

        api.MapGet("/runs/{id}/report", async (string id, string? format, bool? download, ClaimsPrincipal user, IRunService runs, HttpContext http, CancellationToken ct) =>
        {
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
                return Problem(ArgumentMessages.Of(e));
            }

            http.Response.Headers.XContentTypeOptions = "nosniff";
            var content = exporter.Export(run.ReportMarkdown, run.Question);
            return download == true
                ? Results.File(System.Text.Encoding.UTF8.GetBytes(content), exporter.ContentType, $"gannet-{run.Id}{exporter.FileExtension}")
                : Results.Text(content, exporter.ContentType);
        });

        api.MapPost("/runs/{id}/cancel", async (string id, ClaimsPrincipal user, IRunService runs, CancellationToken ct) =>
        {
            var caller = CallerFactory.From(user);
            if (await runs.GetAsync(id, caller, ct) is null)
            {
                return Results.NotFound();
            }

            return await runs.CancelAsync(id, caller, ct) ? Results.Accepted() : Results.Conflict();
        });

        api.MapPost("/runs/{id}/resume", async (string id, ClaimsPrincipal user, IRunService runs, CancellationToken ct) =>
        {
            var caller = CallerFactory.From(user);
            if (await runs.GetAsync(id, caller, ct) is null)
            {
                return Results.NotFound();
            }

            return await runs.ResumeAsync(id, caller, ct) ? Results.Accepted() : Results.Conflict();
        });

        api.MapDelete("/runs/{id}", async (string id, ClaimsPrincipal user, IRunService runs, CancellationToken ct) =>
            await runs.DeleteAsync(id, CallerFactory.From(user), ct) ? Results.NoContent() : Results.NotFound());

        api.MapGet("/services", (IServiceCatalog catalog) => Results.Json(ServicesDto.From(catalog), GannetJson.Options));
    }

    /// <summary>
    /// The request body as a StartRunBody, or the 400 (bad or empty JSON) or 413 (over the limit) to send instead. Reads at most
    /// the limit plus one byte, so a huge body is never held in memory.
    /// </summary>
    private static async Task<(StartRunBody? Body, IResult? Refusal)> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        var tooBig = Results.Problem(detail: $"The request is too large. Send at most {MaxBodyBytes / 1024} KB.", statusCode: StatusCodes.Status413PayloadTooLarge, title: "The request could not be used.");
        if (request.ContentLength > MaxBodyBytes)
        {
            return (null, tooBig);
        }

        var bytes = new byte[MaxBodyBytes + 1];
        var length = 0;
        int read;
        while (length < bytes.Length && (read = await request.Body.ReadAsync(bytes.AsMemory(length), ct)) > 0)
        {
            length += read;
        }

        if (length > MaxBodyBytes)
        {
            return (null, tooBig);
        }

        try
        {
            if (JsonSerializer.Deserialize<StartRunBody>(bytes.AsSpan(0, length), GannetJson.Options) is { } body)
            {
                return (body, null);
            }
        }
        catch (JsonException)
        {
            // Falls through to the message below.
        }

        return (null, Problem("Send a JSON object like {\"question\": \"How do gannets dive?\"}."));
    }

    private static IResult Problem(string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest, title: "The request could not be used.");

    private static string BaseUrl(HttpContext http, IOptions<GannetOptions> options) =>
        options.Value.PublicUrl ?? $"{http.Request.Scheme}://{http.Request.Host}";

    /// <summary>The discriminator of each event type, read once from the <see cref="JsonDerivedTypeAttribute"/> list on <see cref="RunEvent"/>.</summary>
    private static readonly Dictionary<Type, string> EventTypeNames = typeof(RunEvent)
        .GetCustomAttributes(typeof(JsonDerivedTypeAttribute), inherit: false)
        .Cast<JsonDerivedTypeAttribute>()
        .ToDictionary(a => a.DerivedType, a => (string)a.TypeDiscriminator!);

    /// <summary>Each event is serialised once. A client that disconnects ends the stream quietly.</summary>
    internal static async IAsyncEnumerable<SseItem<string>> Stream(IAsyncEnumerable<RunEvent> events, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var enumerator = events.GetAsyncEnumerator(ct);
        while (true)
        {
            try
            {
                if (!await enumerator.MoveNextAsync())
                {
                    yield break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }

            var e = enumerator.Current;
            yield return new SseItem<string>(JsonSerializer.Serialize(e, GannetJson.Options), EventTypeNames[e.GetType()]);
        }
    }
}
