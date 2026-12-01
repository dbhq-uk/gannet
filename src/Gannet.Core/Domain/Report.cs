namespace Gannet.Core.Domain;

public sealed record ReportSection(string Title, string Markdown);

public sealed record Reference(int Number, SourceId Source, Uri Url, string Title, string Formatted);

/// <summary>
/// A finished report. <paramref name="CitationOffsets"/> is where each real citation starts in <paramref name="Markdown"/>
/// (see <see cref="Citations.NumberedSections"/>); null only for a report made before gannet recorded them.
/// </summary>
public sealed record Report(string Markdown, IReadOnlyList<Reference> References, double CitationCoverage, int SectionCount, IReadOnlyList<int>? CitationOffsets = null);
