using Gannet.Core.Citations;
using Gannet.Core.Configuration;
using Gannet.Core.Domain;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Runs;

/// <summary>What a front end may ask for. Anything left out comes from configuration.</summary>
public sealed record ResearchInput
{
    public required string Question { get; init; }
    public string? Model { get; init; }
    public string? FastModel { get; init; }
    public string? Search { get; init; }
    public IReadOnlyList<string>? Readers { get; init; }
    public int? Rounds { get; init; }
    public int? MaxSearches { get; init; }
    public int? MaxPages { get; init; }
    public int? MaxSections { get; init; }
    public string? CitationStyle { get; init; }
}

public sealed class RequestBuilder(IOptions<GannetOptions> options, IServiceCatalog catalog, IChatClientFactory models)
{
    public ResearchRequest Build(ResearchInput input, string owner)
    {
        var question = input.Question?.Trim() ?? string.Empty;
        if (question.Length is < 3 or > 2000)
        {
            throw new ArgumentException("Ask a question of 3 to 2,000 characters.", nameof(input));
        }

        var defaults = options.Value.Defaults;
        var configured = models.Models.Select(m => m.Name).ToList();
        var main = input.Model ?? defaults.Main ?? configured.FirstOrDefault()
            ?? throw new ArgumentException("No model is configured. Add one under Gannet:Models (see docs/configuration.md).", nameof(input));
        RequireModel(main, configured);
        var fast = input.FastModel ?? defaults.Fast;
        if (fast is not null)
        {
            RequireModel(fast, configured);
        }

        var search = input.Search ?? defaults.Search ?? catalog.SearchServices[0].Name;
        catalog.GetSearch(search);
        var readers = (input.Readers is { Count: > 0 } ? input.Readers : defaults.EffectiveReaders).ToList();
        if (readers.Count > catalog.Readers.Count)
        {
            throw new ArgumentException($"Name at most {catalog.Readers.Count} readers, one for each that is configured.", nameof(input));
        }

        if (readers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != readers.Count)
        {
            throw new ArgumentException("Name each reader once.", nameof(input));
        }

        foreach (var reader in readers)
        {
            catalog.GetReader(reader);
        }

        var style = input.CitationStyle ?? defaults.CitationStyle;
        CitationStyles.Get(style);

        RequireRange("Rounds", input.Rounds, 0, 3);
        RequireRange("MaxSearches", input.MaxSearches, 1, 30);
        RequireRange("MaxPages", input.MaxPages, 0, 40);
        RequireRange("MaxSections", input.MaxSections, 1, 12);

        var budget = options.Value.Budget;
        budget = budget with
        {
            MaxRounds = input.Rounds ?? budget.MaxRounds,
            MaxSearches = input.MaxSearches ?? budget.MaxSearches,
            MaxPages = input.MaxPages ?? budget.MaxPages,
            MaxSections = input.MaxSections ?? budget.MaxSections,
        };

        return new ResearchRequest
        {
            Question = question,
            Owner = owner,
            MainModel = main,
            FastModel = fast,
            Search = search,
            Readers = readers,
            Budget = budget.Validated(),
            CitationStyle = style.ToLowerInvariant(),
        };
    }

    private static void RequireRange(string field, int? value, int min, int max)
    {
        if (value is { } v && (v < min || v > max))
        {
            throw new ArgumentException($"{field} must be {min} to {max}.", field);
        }
    }

    private static void RequireModel(string name, IReadOnlyList<string> configured)
    {
        if (!configured.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw new UnknownServiceException("model", name, configured);
        }
    }
}
