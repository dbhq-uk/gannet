using Gannet.Core.Events;
using Gannet.Core.Storage;

namespace Gannet.Research.Runs;

public sealed record RunProgress(string? Step, int Sources, int PagesRead, int Findings, int SectionsWritten, int SectionsTotal, int Events)
{
    public static RunProgress From(IReadOnlyList<RunEvent> events)
    {
        string? step = null;
        int sources = 0, pages = 0, findings = 0, written = 0, total = 0;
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
                    sources += r.Sources.Count;
                    break;
                case PageRead:
                    pages++;
                    break;
                case SourceScored:
                    step = "score";
                    break;
                case FindingsExtracted f:
                    step = "extract";
                    findings += f.Findings.Count;
                    break;
                case GapChecked:
                    step = "gap-check";
                    break;
                case SectionStarted s:
                    step = "write";
                    total = s.Total;
                    break;
                case SectionWritten:
                    written++;
                    break;
                case ReportReady:
                    step = "assemble";
                    break;
            }
        }

        return new RunProgress(step, sources, pages, findings, written, total, events.Count);
    }
}

public sealed record RunView(RunRecord Run, RunProgress Progress);
