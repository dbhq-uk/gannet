using System.ComponentModel;
using System.Security.Claims;
using Gannet.Core.Configuration;
using Gannet.Core.Domain;
using Gannet.Core.Services;
using Gannet.Research.Runs;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Gannet.Research.Mcp;

public sealed record StartResearchResult(string RunId, RunStatus Status, string? LiveUrl, AskedBeforeDto? AskedBefore, string Next);

public sealed record ListRunsResult(IReadOnlyList<RunSummaryDto> Runs);

/// <summary>gannet's MCP tools: start a run, then fetch it. Served over HTTP by the web host and over stdio by the CLI.</summary>
[McpServerToolType]
public sealed class GannetMcpTools(IRunService runs, RequestBuilder requests, IServiceCatalog catalog, IOptions<GannetOptions> options)
{
    private const int MaxWaitSeconds = 60;

    [McpServerTool(Name = "start_research", Title = "Start research", OpenWorld = true)]
    [Description("Starts researching a question on the web and returns at once with a run ID. A run takes several minutes. Call get_research with the run ID to follow it and to get the report, in which every claim cites a source.")]
    public async Task<StartResearchResult> StartResearchAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("The question to research")] string question,
        [Description("Configured model for planning, searching and writing. Leave out for the default; list_services shows the names.")] string? model = null,
        [Description("Configured model for reading sources. Leave out for the default.")] string? fastModel = null,
        [Description("Configured search service. Leave out for the default.")] string? search = null,
        [Description("Readers to try in order. Leave out for the default.")] string[]? readers = null,
        [Description("Follow-up search rounds, 0 to 3. Leave out for the default.")] int? rounds = null,
        CancellationToken cancellationToken = default)
    {
        var caller = CallerOf(context);
        ResearchRequest request;
        try
        {
            request = requests.Build(new ResearchInput { Question = question, Model = model, FastModel = fastModel, Search = search, Readers = readers, Rounds = rounds }, caller.Owner);
        }
        catch (ArgumentException e)
        {
            throw new McpException(ArgumentMessages.Of(e));
        }

        var previous = await runs.FindPreviousAsync(caller, request.Question, cancellationToken);
        var record = await runs.StartAsync(request, cancellationToken);
        return new StartResearchResult(
            record.Id,
            record.Status,
            options.Value.PublicUrl is { } url ? $"{url.TrimEnd('/')}/runs/{record.Id}" : null,
            previous is null ? null : new AskedBeforeDto(previous.Id, previous.CreatedAt),
            "Call get_research with this runId and waitSeconds 60 until status is completed, failed or cancelled.");
    }

    [McpServerTool(Name = "get_research", Title = "Get research", ReadOnly = true)]
    [Description("Returns a run's status and progress, and the cited report once it is complete. waitSeconds (0 to 60) holds the call open until something changes, so call it with 60 rather than in a tight loop.")]
    public async Task<RunDto> GetResearchAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("The runId from start_research")] string runId,
        [Description("Seconds to wait for a change, 0 to 60")] int waitSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var view = await runs.WaitAsync(runId, CallerOf(context), TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, MaxWaitSeconds)), cancellationToken)
            ?? throw new McpException($"There is no run '{runId}'.");
        return RunDtos.From(view.Run, view.Progress, options.Value.PublicUrl ?? string.Empty, options.Value.PublicUrl is not null);
    }

    [McpServerTool(Name = "list_runs", Title = "List runs", ReadOnly = true)]
    [Description("Lists your runs, newest first.")]
    public async Task<ListRunsResult> ListRunsAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("How many runs to return, 1 to 100")] int limit = 20,
        CancellationToken cancellationToken = default) =>
        new([.. (await runs.ListAsync(CallerOf(context), all: false, cancellationToken)).Take(Math.Clamp(limit, 1, 100)).Select(RunDtos.Summary)]);

    [McpServerTool(Name = "list_services", Title = "List services", ReadOnly = true)]
    [Description("Lists the configured models, search services and readers that start_research can use, with each service's terms note.")]
    public ServicesDto ListServices() => ServicesDto.From(catalog);

    /// <summary>No user at all (stdio) is the local user. A user who is not signed in is refused as an invalid request, never an internal error.</summary>
    private static Caller CallerOf(RequestContext<CallToolRequestParams> context)
    {
        try
        {
            // The HTTP transport puts the signed-in user on the request; over stdio there is none. A bare ClaimsPrincipal
            // parameter cannot be bound over stdio, so the user is read from the request context.
            return CallerFactory.From(context.User);
        }
        catch (SignedOutCallerException e)
        {
            throw new McpProtocolException(e.Message, McpErrorCode.InvalidRequest);
        }
    }
}
