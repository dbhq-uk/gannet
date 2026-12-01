using Gannet.Core.Events;
using Gannet.Core.Storage;

namespace Gannet.Research.Runs;

public sealed record RunProgress(string? Step, int Sources, int PagesRead, int Findings, int SectionsWritten, int SectionsTotal, int Events)
{
    public static RunProgress From(IReadOnlyList<RunEvent> events)
    {
        string? step = null;
        int total = 0;
        // A run resumed from a checkpoint can emit the same event again, so count distinct keys.
        HashSet<int> sources = [], pages = [], written = [];
        Dictionary<int, int> findings = [];
        foreach (var e in events)
        {
            switch (e)
            {
                case PlanReady p:
                    step = "plan";
                    total = p.Plan.Outline.Count;
                    break;
                case SearchStarted:
                    step = "search";
                    break;
                case SearchResults r:
                    foreach (var source in r.Sources)
                    {
                        sources.Add(source.Id.Number);
                    }


                    break;
                case PageRead pr:
                    pages.Add(pr.Source.Number);
                    break;
                case SourceScored:
                    step = "score";
                    break;
                case FindingsExtracted f:
                    step = "extract";
                    findings[f.Source.Number] = f.Findings.Count;
                    break;
                case GapChecked:
                    step = "gap-check";
                    break;
                case SectionStarted s:
                    step = "write";
                    total = s.Total;
                    break;
                case SectionWritten w:
                    written.Add(w.Index);
                    break;
                case ReportReady:
                    step = "assemble";
                    break;
            }
        }

        return new RunProgress(step, sources.Count, pages.Count, findings.Values.Sum(), written.Count, total, events.Count);
    }
}

public sealed record RunView(RunRecord Run, RunProgress Progress);
