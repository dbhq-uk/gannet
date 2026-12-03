using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Research.Workflow;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class ResearchWorkflowTests
{
    [Fact]
    public async Task Fixed_mode_with_one_follow_up_round_produces_a_cited_report()
    {
        using var h = new Harness(ResearchMode.Fixed, rounds: 1);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        var report = result.Output!.Report!;
        Assert.DoesNotContain("[S", report.Markdown, StringComparison.Ordinal);
        Assert.Contains("[1]", report.Markdown, StringComparison.Ordinal);
        Assert.Contains("gannet nesting sites", h.Search.Queries);
        Assert.Contains(result.Events, e => e is GapChecked { SearchingAgain: true });
        Assert.Contains(result.Events, e => e is CitationRemoved { Citation: "[S99]" });
        Assert.Equal(4, result.Output.Sources.Count);
        Assert.True(report.CitationCoverage > 0.9);
        Harness.AssertNoSentinelSaved(result.Events, result.Output);
    }

    [Fact]
    public async Task Every_reference_is_a_page_the_run_read_and_a_search_result_alone_is_never_cited()
    {
        // Two pages for the whole run: the search finds four sources and reads S1 and S2. The writer also cites S3,
        // which was only a search result, so it gave no findings, was not given to the writer, and its citation is
        // removed.
        using var h = new Harness(ResearchMode.Fixed, rounds: 0, maxPages: 2);
        h.Overrides["writer"] = _ => ScriptedChatClient.Text(ScriptedResearch.SectionText + " Gannets also appear in a search result that was never read [S3].");
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        var output = result.Output!;
        var read = output.Sources.Where(s => s.PageRead).Select(s => s.Id).ToHashSet();
        Assert.Equal([1, 2], read.Select(id => id.Number).Order());
        Assert.True(output.Sources.Count > 2);
        Assert.All(output.Findings, f => Assert.Contains(f.Source, read));
        Assert.All(output.Sources.Where(s => !s.PageRead), s => Assert.False(s.Extracted));
        var references = output.Report!.References;
        Assert.NotEmpty(references);
        Assert.All(references, r => Assert.Contains(r.Source, read));
        Assert.Contains(result.Events, e => e is CitationRemoved { Citation: "[S3]" });
        Harness.AssertNoSentinelSaved(result.Events, output);
    }

    [Fact]
    public async Task A_run_whose_page_budget_reads_one_source_says_the_page_budget_stopped_it()
    {
        using var h = new Harness(ResearchMode.Fixed, rounds: 0, maxPages: 1);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        var guard = Assert.IsType<ResearchGuardException>(result.Error);
        Assert.Contains("Only 1 usable source was found; at least 2 are needed.", guard.Message, StringComparison.Ordinal);
        Assert.Contains("the page budget was spent", guard.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Usage_events_add_up_to_the_scripted_models_usage()
    {
        using var h = new Harness(ResearchMode.Fixed, rounds: 1);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        var usage = result.Events.OfType<ModelUsage>().ToList();
        Assert.Equal(h.Model.Calls.Count, usage.Sum(u => u.Calls));
        Assert.Equal(10L * h.Model.Calls.Count, usage.Sum(u => u.InputTokens));
        Assert.Equal(5L * h.Model.Calls.Count, usage.Sum(u => u.OutputTokens));
    }

    [Fact]
    public async Task Saved_chat_keeps_gannets_own_lines_as_notes_and_the_models_text_as_replies()
    {
        const string note = "The extractor's answer could not be read, so this source has no findings.";
        using var h = new Harness(ResearchMode.Fixed, rounds: 0);
        // The extractor's answer for one source is not JSON, so Extract saves its own note for that source.
        h.Overrides["extractor"] = messages => ScriptedChatClient.UserText(messages).Contains("Source: Colonies", StringComparison.Ordinal)
            ? ScriptedChatClient.Text("not json at all")
            : ScriptedChatClient.Text("""{"findings":["A finding."]}""");
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        var chat = result.Events.Where(e => e is not ITransientEvent).OfType<ChatEntry>().ToList();
        Assert.Contains(chat, c => c.Kind == ChatEntryKind.Note && c.Text == note);
        Assert.DoesNotContain(chat, c => c.Kind == ChatEntryKind.Reply && c.Text.Contains(note, StringComparison.Ordinal));
        Assert.Contains(chat, c => c.Kind == ChatEntryKind.Reply && c.Text.Contains("dive into the sea", StringComparison.Ordinal));
        var notes = chat.Where(c => c.Kind == ChatEntryKind.Note).Select(c => c.Text).Distinct().ToList();
        Assert.NotEmpty(notes);
        Assert.DoesNotContain(chat, c => c.Kind == ChatEntryKind.Reply && notes.Any(n => c.Text.Contains(n, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Agent_mode_runs_the_search_agent_once_per_round()
    {
        using var h = new Harness(ResearchMode.Agent, rounds: 1);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        Assert.NotNull(result.Output!.Report);
        // One ModelUsage per model call (Task 24 ruling): each round's agent makes 4 calls (3 tool calls, then the answer).
        Assert.Equal(2 * 4, result.Events.Count(e => e is ModelUsage { Step: "search" }));
        Assert.DoesNotContain(result.Events, e => e is SearchStarted { Query: "gannet colonies" }); // the agent chose its own search
    }

    [Fact]
    public async Task Zero_rounds_never_runs_the_gap_model()
    {
        using var h = new Harness(ResearchMode.Fixed, rounds: 0);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        Assert.Null(result.Error);
        Assert.DoesNotContain(h.Model.Calls, c => ScriptedChatClient.RoleOf(c, null) == "gap checker");
        Assert.DoesNotContain("gannet nesting sites", h.Search.Queries);
    }

    [Fact]
    public async Task No_results_anywhere_stops_with_the_guard_message()
    {
        using var h = new Harness(ResearchMode.Fixed, rounds: 1, search: _ => []);
        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);

        var guard = Assert.IsType<ResearchGuardException>(result.Error);
        Assert.Contains("at least 2 are needed", guard.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_the_run_stops_a_blocked_writer_without_output()
    {
        using var cts = new CancellationTokenSource();
        using var h = new Harness(ResearchMode.Fixed, rounds: 0, runCancellation: cts.Token);
        var writerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Model.Streamer = (_, _, ct) => Blocked(writerStarted, ct);

        var running = WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);
        await writerStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await cts.CancelAsync();
        var result = await running.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(result.Output);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
    }

    [Fact]
    public async Task Cancelling_the_run_stops_a_blocked_planner_without_output()
    {
        using var cts = new CancellationTokenSource();
        using var h = new Harness(ResearchMode.Fixed, rounds: 0, runCancellation: cts.Token);
        h.World.PlannerGate = new TaskCompletionSource();

        var running = WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial);
        await h.World.PlannerStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await cts.CancelAsync();
        var result = await running.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(result.Output);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
        Assert.Empty(result.Events.OfType<PlanReady>());
    }

    [Fact]
    public async Task A_run_whose_token_is_already_cancelled_never_calls_the_model()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        using var h = new Harness(ResearchMode.Fixed, rounds: 0, runCancellation: cts.Token);

        var result = await WorkflowRunner.RunAsync(ResearchWorkflow.Build(h.Context), h.Initial).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(result.Output);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
        Assert.False(h.World.PlannerStarted.Task.IsCompleted);
        Assert.Empty(h.Model.Calls);
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> Blocked(TaskCompletionSource started, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct);
        yield break;
    }

    [Fact]
    public async Task Parallel_chat_logs_through_the_real_workflow_lose_no_entries()
    {
        using var h = new Harness();
        var step = new ParallelEmitter(h.Context);
        var workflow = new WorkflowBuilder(step).WithOutputFrom(step).Build();
        var result = await WorkflowRunner.RunAsync(workflow, h.Initial);

        Assert.Null(result.Error);
        var entries = result.Events.OfType<ChatEntry>().ToList();
        Assert.Equal(ParallelEmitter.Logs * ParallelEmitter.Entries, entries.Count);
        Assert.Equal(ParallelEmitter.Logs * ParallelEmitter.Entries, entries.Select(e => e.EntryId).Distinct().Count());
    }

    private sealed class ParallelEmitter(RunContext run) : Executor<ResearchState, ResearchState>("parallel-emitter")
    {
        public const int Logs = 4;
        public const int Entries = 200;

        public override async ValueTask<ResearchState> HandleAsync(ResearchState state, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            var emit = run.EmitterFor(context, cancellationToken);
            await Task.WhenAll(Enumerable.Range(0, Logs).Select(async n =>
            {
                var log = new ChatLog(emit, ChatLane.Read, $"read-S{n}", $"S{n}");
                for (var i = 0; i < Entries; i++)
                {
                    await Task.Yield();
                    await log.NoteAsync($"note {i}");
                }
            }));
            return state;
        }
    }
}
