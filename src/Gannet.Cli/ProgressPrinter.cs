using System.Globalization;
using Gannet.Core.Events;

namespace Gannet.Cli;

/// <summary>One plain line per event that matters to a person watching a run in a terminal.</summary>
public sealed class ProgressPrinter(TextWriter writer)
{
    public void Print(RunEvent e)
    {
        var line = e switch
        {
            RunStarted s => $"gannet: {s.Mode.ToString().ToLowerInvariant()} mode; main {s.MainModel}, fast {s.FastModel}; search {s.Search}; readers {string.Join(", ", s.Readers)}{(s.Resumed ? "; resumed" : string.Empty)}",
            PlanReady p => $"plan: {p.Plan.Queries.Count} searches, {p.Plan.Outline.Count} sections",
            SearchStarted s => $"search: {s.Query}",
            SearchResults r => $"  found {r.Sources.Count}: {string.Join(" ", r.Sources.Select(x => x.Id))}",
            SearchFailed f => $"  search failed ({f.Error}): {f.Message}",
            PageRead r => string.Create(CultureInfo.InvariantCulture, $"  read {r.Source} via {r.Reader} ({r.Characters:N0} characters)"),
            PageReadFailed f => $"  {f.Reader} could not read {f.Source} ({f.Error})",
            SourceScored s when !s.Included => $"  {s.Source} left out: credibility {s.Score}",
            FindingsExtracted f => $"  {f.Source}: {f.Findings.Count} findings",
            GapChecked g when g.SearchingAgain => $"gap check: searching again ({g.FollowUps.Count} {(g.FollowUps.Count == 1 ? "search" : "searches")})",
            GapChecked => "gap check: no gaps",
            SectionStarted s => $"writing {s.Index + 1}/{s.Total}: {s.Title}",
            CitationRemoved c => $"  removed {c.Citation} in {c.Section}: {c.Reason}",
            ReportReady r => string.Create(CultureInfo.InvariantCulture, $"report ready: {r.References} references, citation coverage {r.CitationCoverage:P0}").Replace(" %", "%", StringComparison.Ordinal),
            RunFinished f => $"finished: {f.Status.ToString().ToLowerInvariant()}{(f.Error is null ? string.Empty : " - " + f.Error)}",

            // Only gannet's own notes, from the saved entry. The live copy of a note would print it twice, and
            // any other entry is model or page text, which never goes to the terminal.
            ChatEntry { Kind: ChatEntryKind.Note } n => "gannet: " + n.Text,
            _ => null,
        };

        if (line is not null)
        {
            writer.WriteLine(line);
        }
    }
}
