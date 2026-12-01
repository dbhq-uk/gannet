using Gannet.Core.Domain;
using Gannet.Core.Services;
using Gannet.Core.Storage;

namespace Gannet.Research.Runs;

/// <summary>The body of POST /api/runs, and what MCP and the CLI's --server send.</summary>
public sealed record StartRunBody(
    string Question,
    string? Model = null,
    string? FastModel = null,
    string? Search = null,
    IReadOnlyList<string>? Readers = null,
    int? Rounds = null,
    int? MaxSearches = null,
    int? MaxPages = null,
    int? MaxSections = null,
    string? CitationStyle = null)
{
    public ResearchInput ToInput() => new()
    {
        Question = Question ?? string.Empty,
        Model = Model,
        FastModel = FastModel,
        Search = Search,
        Readers = Readers,
        Rounds = Rounds,
        MaxSearches = MaxSearches,
        MaxPages = MaxPages,
        MaxSections = MaxSections,
        CitationStyle = CitationStyle,
    };
}

public sealed record RunSettingsDto(string Model, string? FastModel, string Search, IReadOnlyList<string> Readers, int Rounds, string CitationStyle);

public sealed record ReportDto(string Markdown, IReadOnlyList<Reference> References, double CitationCoverage);

public sealed record RunLinks(string Self, string Events, string? Report, string? Live);

public sealed record AskedBeforeDto(string Id, DateTimeOffset CreatedAt);

public sealed record RunDto(
    string Id,
    RunStatus Status,
    string Question,
    string Owner,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    ResearchMode? Mode,
    RunSettingsDto Settings,
    RunProgress? Progress,
    ReportDto? Report,
    string? Error,
    UsageTotals Usage,
    RunLinks? Links,
    AskedBeforeDto? AskedBefore);

public sealed record RunSummaryDto(string Id, string Owner, RunStatus Status, string Question, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

public sealed record ServicesDto(IReadOnlyList<ModelDescriptor> Models, IReadOnlyList<ServiceDescriptor> Search, IReadOnlyList<ServiceDescriptor> Readers)
{
    public static ServicesDto From(IServiceCatalog catalog) => new(catalog.Models, catalog.SearchServices, catalog.Readers);
}

public static class RunDtos
{
    public static RunDto From(RunRecord run, RunProgress? progress, string? baseUrl, bool uiEnabled, RunSummary? askedBefore = null)
    {
        var root = baseUrl?.TrimEnd('/');
        var request = run.Request;
        return new RunDto(
            run.Id,
            run.Status,
            run.Question,
            run.Owner,
            run.CreatedAt,
            run.StartedAt,
            run.FinishedAt,
            run.Mode,
            new RunSettingsDto(request.MainModel, request.FastModel, request.Search, request.Readers, request.Budget.MaxRounds, request.CitationStyle),
            progress,
            run.ReportMarkdown is null ? null : new ReportDto(run.ReportMarkdown, run.References, run.CitationCoverage ?? 0),
            run.Error,
            run.Usage,
            root is null ? null : new RunLinks(
                $"{root}/api/runs/{run.Id}",
                $"{root}/api/runs/{run.Id}/events",
                run.ReportMarkdown is null ? null : $"{root}/api/runs/{run.Id}/report",
                uiEnabled ? $"{root}/runs/{run.Id}" : null),
            askedBefore is null ? null : new AskedBeforeDto(askedBefore.Id, askedBefore.CreatedAt));
    }

    public static RunSummaryDto Summary(RunSummary run) => new(run.Id, run.Owner, run.Status, run.Question, run.CreatedAt, run.FinishedAt);
}
