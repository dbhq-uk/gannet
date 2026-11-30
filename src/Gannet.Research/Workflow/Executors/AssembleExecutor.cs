using Gannet.Core.Events;
using Gannet.Core.Reports;
using Microsoft.Agents.AI.Workflows;

namespace Gannet.Research.Workflow.Executors;

/// <summary>Code step: numbers the citations, builds the reference list and yields the finished run.</summary>
[YieldsOutput(typeof(ResearchState))]
public sealed class AssembleExecutor(RunContext run) : Executor<ResearchState>(ExecutorIds.Assemble)
{
    private const int MinimumReportCharacters = 500;

    public override async ValueTask HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken handlerToken = default)
    {
        using var runLink = run.LinkCancellation(handlerToken);
        var cancellationToken = runLink.Token;
        var emit = run.EmitterFor(context, cancellationToken);
        var plan = state.Plan ?? throw new InvalidOperationException("The report needs a plan.");
        var accessed = DateOnly.FromDateTime(run.Time.GetUtcNow().UtcDateTime);
        var report = ReportAssembler.Assemble(state.Question, plan, state.Sections, state.Sources, run.CitationStyle, accessed);

        if (report.Markdown.Length < MinimumReportCharacters)
        {
            throw new ResearchGuardException(ExecutorIds.Assemble,
                "The report came out under 500 characters, too short to be useful. Try a broader question or a larger budget.");
        }

        await emit(new ReportReady(report.CitationCoverage, report.References.Count));
        await context.YieldOutputAsync(state with { Report = report }, cancellationToken);
    }
}
