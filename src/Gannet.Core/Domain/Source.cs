namespace Gannet.Core.Domain;

/// <summary>
/// A source found during a run. Holds metadata only: never page text or snippets, which stay in memory
/// for one run (some providers' terms forbid storing them).
/// </summary>
public sealed record Source(SourceId Id, Uri Url, string Title, string Service, string Query, int Round)
{
    public SourceScore? Score { get; init; }

    /// <summary>True once the credibility score is at or above the run's minimum.</summary>
    public bool Included { get; init; }

    /// <summary>True once page text was obtained in this run (by a reader or with the search result).</summary>
    public bool PageRead { get; init; }

    /// <summary>Which reader or search service supplied the page text.</summary>
    public string? Reader { get; init; }

    public bool Extracted { get; init; }

    /// <summary>
    /// True once the extract step took this source's findings from its page. Only these findings are given to the
    /// writer and cited. A run saved by 1.0.0 has it false everywhere, because 1.0.0 also took findings from search
    /// snippets, so a resumed 1.0.0 run extracts a read page again and cites none of its old findings.
    /// </summary>
    public bool ExtractedFromPage { get; init; }
}

public sealed record SourceScore(int Value, CredibilityLevel Level, IReadOnlyList<string> Rules)
{
    // A record compares a list by reference, so a score that has been through JSON (a checkpoint, a saved run) would
    // never equal the original. Compare the rules by content instead.
    public bool Equals(SourceScore? other) =>
        other is not null && Value == other.Value && Level == other.Level && Rules.SequenceEqual(other.Rules);

    public override int GetHashCode() => HashCode.Combine(Value, Level, Rules.Count);
}

/// <summary>A short pointer to a source for events and lists.</summary>
public sealed record SourceRef(SourceId Id, string Title, Uri Url);
