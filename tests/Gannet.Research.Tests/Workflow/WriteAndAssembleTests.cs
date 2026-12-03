using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace Gannet.Research.Tests.Workflow;

public class WriteAndAssembleTests
{
    private static ResearchState Ready(Harness h) => h.Initial with
    {
        Plan = new ResearchPlan("Gannets", ["How gannets dive", "Where gannets nest"], [new PlannedQuery("q", "p")], ["Diving", "Colonies"]),
        Sources =
        [
            new(new SourceId(1), new Uri("https://a.example/dive"), "Diving", "fake", "q", 0) { Included = true, Extracted = true, PageRead = true, ExtractedFromPage = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
            new(new SourceId(2), new Uri("https://c.example/colony"), "Colonies", "fake", "q", 0) { Included = true, Extracted = true, PageRead = true, ExtractedFromPage = true, Score = new SourceScore(55, CredibilityLevel.Medium, []) },
        ],
        Findings = [new(new SourceId(1), "Gannets dive from 30 m."), new(new SourceId(2), "Gannets nest in colonies.")],
    };

    private static ResearchState WithSections(ResearchState state, int count) => state with
    {
        Plan = state.Plan! with { Outline = [.. Enumerable.Range(1, count).Select(i => $"Section {i}")] },
    };

    private static bool IsSection(IReadOnlyList<ChatMessage> messages, string title) =>
        ScriptedChatClient.UserText(messages).Contains($"Section: {title}\n", StringComparison.Ordinal);

    private static async IAsyncEnumerable<ChatResponseUpdate> DefaultStream()
    {
        foreach (var update in ScriptedChatClient.Text(ScriptedResearch.SectionText).ToChatResponseUpdates())
        {
            yield return update;
            await Task.Yield();
        }
    }

    // A streamed answer: the chunks, then (when given) a usage update and a finish update, or a failure part-way.
    private static async IAsyncEnumerable<ChatResponseUpdate> Stream(string[] chunks, ChatFinishReason? finish, Exception? failAfter = null, long input = 10, long output = 5, bool usage = true)
    {
        foreach (var chunk in chunks)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, chunk);
            await Task.Yield();
        }

        if (usage)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = input, OutputTokenCount = output })]);
        }

        if (failAfter is not null)
        {
            throw failAfter;
        }

        if (finish is not null)
        {
            yield return new ChatResponseUpdate { Role = ChatRole.Assistant, FinishReason = finish };
        }
    }

    private static readonly string LongText = ScriptedResearch.SectionText.Replace(" [S99]", string.Empty, StringComparison.Ordinal);

    private static string[] Pieces(string text) => [.. text.Chunk(40).Select(c => new string(c))];

    [Fact]
    public async Task Writes_each_section_streams_it_and_removes_unknown_citations()
    {
        using var h = new Harness();
        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Diving", "Colonies"], state.Sections.Select(s => s.Title));
        Assert.All(state.Sections, s => Assert.DoesNotContain("[S99]", s.Markdown, StringComparison.Ordinal));
        Assert.All(state.Sections, s => Assert.Contains("[S1]", s.Markdown, StringComparison.Ordinal));
        Assert.Equal(2, events.Count(e => e is CitationRemoved { Citation: "[S99]" }));
        Assert.Contains(events, e => e is SectionDelta);
        Assert.Equal(2, events.Count(e => e is SectionWritten));

        var replies = events.OfType<ChatEntry>().Where(c => c.Lane == ChatLane.Write && c.Kind == ChatEntryKind.Reply).ToList();
        Assert.Equal(2, replies.Count);
        Assert.All(replies, r => Assert.DoesNotContain("[S99]", r.Text, StringComparison.Ordinal));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task The_writer_is_given_only_included_sources_with_findings()
    {
        using var h = new Harness();
        var ready = Ready(h);
        ready = ready with { Sources = [ready.Sources[0], ready.Sources[1] with { Included = false }] };

        var (state, _) = await h.RunStepAsync(new WriteExecutor(h.Context), ready);

        Assert.All(state.Sections, s => Assert.DoesNotContain("[S2]", s.Markdown, StringComparison.Ordinal));
        Assert.DoesNotContain(h.Model.Calls, c => ScriptedChatClient.UserText(c).Contains("[S2]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Findings_of_a_source_whose_page_was_not_read_never_reach_the_writer()
    {
        // A run saved by 1.0.0 can hold findings that came from a search snippet. Resumed now, they are not given to the
        // writer, and a citation of that source is removed.
        using var h = new Harness();
        var ready = Ready(h);
        ready = ready with { Sources = [ready.Sources[0], ready.Sources[1] with { ExtractedFromPage = false }] };

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), ready);

        Assert.DoesNotContain(h.Model.Calls, c => ScriptedChatClient.UserText(c).Contains("[S2]", StringComparison.Ordinal));
        Assert.All(state.Sections, s => Assert.DoesNotContain("[S2]", s.Markdown, StringComparison.Ordinal));
        Assert.Contains(events, e => e is CitationRemoved { Citation: "[S2]" });
    }

    [Fact]
    public async Task Assemble_removes_a_saved_citation_of_a_source_whose_page_was_not_read()
    {
        // A run saved by 1.0.0 and resumed at assemble can carry a section that cites a search result only.
        using var h = new Harness();
        var ready = Ready(h);
        var state = ready with
        {
            Sources = [ready.Sources[0], ready.Sources[1] with { ExtractedFromPage = false }],
            Sections = [new ReportSection("Colonies", $"{Filler} They nest in colonies [S2].\n\n{Filler} They dive from height [S1].")],
        };

        var (done, events) = await h.RunStepAsync(new AssembleExecutor(h.Context), state);

        Assert.Equal([new SourceId(1)], done.Report!.References.Select(r => r.Source));
        Assert.Contains(events, e => e is CitationRemoved { Section: "Colonies", Citation: "[S2]" });
        Assert.Equal(1, Assert.Single(events.OfType<ReportReady>()).References);
    }

    [Fact]
    public async Task A_citation_of_an_included_source_the_writer_was_not_given_is_removed()
    {
        // S3 is included but has no findings, so it is not in the prompt. The writer may not cite it, even though the run fetched it.
        using var h = new Harness();
        var ready = Ready(h);
        ready = ready with
        {
            Sources = [.. ready.Sources, new(new SourceId(3), new Uri("https://e.example/x"), "Extra", "fake", "q", 0) { Included = true, Extracted = true }],
        };
        h.Overrides["writer"] = _ => ScriptedChatClient.Text(ScriptedResearch.SectionText.Replace("[S99]", "[S3]", StringComparison.Ordinal));

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), ready);

        Assert.All(state.Sections, s => Assert.DoesNotContain("[S3]", s.Markdown, StringComparison.Ordinal));
        Assert.Equal(2, events.Count(e => e is CitationRemoved { Citation: "[S3]" }));
    }

    [Fact]
    public async Task A_source_cut_from_the_prompt_to_fit_the_context_cannot_be_cited()
    {
        using var h = new Harness(capabilities: new ModelCapabilities(3000, true));    // room for 1,000 characters of findings
        var ready = Ready(h);
        ready = ready with { Findings = [ready.Findings[0], new(new SourceId(2), new string('y', 2000))] };
        h.Overrides["writer"] = _ => ScriptedChatClient.Text(ScriptedResearch.SectionText);

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), ready);

        Assert.DoesNotContain(h.Model.Calls, c => ScriptedChatClient.UserText(c).Contains("[S2]", StringComparison.Ordinal));
        Assert.All(state.Sections, s => Assert.DoesNotContain("[S2]", s.Markdown, StringComparison.Ordinal));
        Assert.Equal(2, events.Count(e => e is CitationRemoved { Citation: "[S2]" }));
    }

    [Fact]
    public async Task No_page_text_reaches_the_writer()
    {
        using var h = new Harness();
        var searched = (await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial)).Output;
        searched = (await h.RunStepAsync(new FixedSearchExecutor(h.Context), searched)).Output;
        searched = (await h.RunStepAsync(new ScoreExecutor(h.Context), searched)).Output;
        searched = (await h.RunStepAsync(new ExtractExecutor(h.Context), searched)).Output;

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), searched);

        var calls = h.Model.Calls.Where(c => ScriptedChatClient.RoleOf(c, null) == "writer").ToList();
        Assert.NotEmpty(calls);
        Assert.All(calls, c => Assert.DoesNotContain(ScriptedResearch.PageSentinel, string.Join("\n", c.Select(m => m.Text)), StringComparison.Ordinal));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Each_section_saves_its_instructions_input_and_checked_reply_in_the_write_lane()
    {
        using var h = new Harness();
        var (_, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        var chat = events.OfType<ChatEntry>().Where(c => c.Chat == "write-0").ToList();
        Assert.All(chat, c => Assert.Equal(ChatLane.Write, c.Lane));
        Assert.Equal([ChatEntryKind.Instructions, ChatEntryKind.Input, ChatEntryKind.Reply], chat.Select(c => c.Kind));
        Assert.Contains("Section: Diving", chat[1].Text, StringComparison.Ordinal);
        Assert.Contains("Gannets dive from 30 m.", chat[1].Text, StringComparison.Ordinal);
        Assert.All(events.OfType<SectionDelta>(), d => Assert.IsAssignableFrom<ITransientEvent>(d));
        Assert.Empty(events.OfType<ChatEntryLive>());
    }

    [Fact]
    public async Task The_deltas_of_a_section_join_to_the_text_the_model_streamed()
    {
        using var h = new Harness();
        h.Model.Streamer = (_, _, _) => Stream(Pieces(LongText), ChatFinishReason.Stop);

        var (_, events) = await h.RunStepAsync(new WriteExecutor(h.Context), WithSections(Ready(h), 1));

        Assert.Equal(LongText, string.Concat(events.OfType<SectionDelta>().Where(d => d.Index == 0).Select(d => d.Text)));
    }

    // ---- How the stream ended ----

    [Fact]
    public async Task A_section_cut_off_at_the_output_limit_keeps_its_text_and_says_so()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving") ? Stream(Pieces(LongText), ChatFinishReason.Length) : DefaultStream();

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Diving", "Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains("[S1]", state.Sections[0].Markdown, StringComparison.Ordinal);
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Note && c.Text.Contains("cut off at the model's output limit", StringComparison.Ordinal));
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Reply && c.Text.Contains("cut off", StringComparison.Ordinal));
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Reply && c.Text.Contains("[S1]", StringComparison.Ordinal));
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Chat == "write-1" && c.Text.Contains("cut off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_section_the_provider_filtered_is_dropped_and_the_others_carry_on()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving") ? Stream(Pieces(LongText), ChatFinishReason.ContentFilter) : DefaultStream();

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Note && c.Text.Contains("stopped by the provider", StringComparison.Ordinal) && c.Text.Contains("dropped", StringComparison.Ordinal));
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Reply);
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Reply && c.Text.Contains("Northern gannets", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_that_ends_without_a_finish_reason_is_a_failed_stream_and_the_section_is_dropped()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving") ? Stream(Pieces(LongText), finish: null) : DefaultStream();

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Kind == ChatEntryKind.Note && c.Text.Contains("ended without finishing; the section was dropped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_that_ends_with_no_updates_at_all_is_dropped()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving") ? Stream([], finish: null, usage: false) : DefaultStream();

        var (state, _) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
    }

    [Fact]
    public async Task An_unrecognised_finish_reason_drops_the_section()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving") ? Stream(Pieces(LongText), ChatFinishReason.ToolCalls) : DefaultStream();

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Text.Contains("does not recognise", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_that_fails_part_way_drops_that_section_but_keeps_the_tokens_it_reported()
    {
        using var h = new Harness();
        h.Model.Streamer = (m, _, _) => IsSection(m, "Diving")
            ? Stream(Pieces(LongText)[..2], finish: null, failAfter: new ServiceFailedException("model", "The model service failed."), input: 77, output: 33)
            : DefaultStream();

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains(events.OfType<ModelUsage>(), u => u.InputTokens == 77 && u.OutputTokens == 33);
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Text.Contains("failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_section_under_50_characters_is_dropped()
    {
        using var h = new Harness();
        h.Overrides["writer"] = m => ScriptedChatClient.Text(IsSection(m, "Diving") ? "Too short [S1]." : ScriptedResearch.SectionText);

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Equal(2, events.Count(e => e is SectionWritten));
    }

    // ---- Usage ----

    [Fact]
    public async Task Each_section_reports_its_tokens_once_and_state_usage_matches_the_events()
    {
        using var h = new Harness();
        var ready = Ready(h) with { Usage = new UsageTotals(2, 100, 50) };
        h.Overrides["writer"] = _ => ScriptedChatClient.Text(ScriptedResearch.SectionText, 123, 45);

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), ready);

        var usage = events.OfType<ModelUsage>().ToList();
        Assert.Equal(2, usage.Count);
        Assert.All(usage, u =>
        {
            Assert.Equal("write", u.Step);
            Assert.Equal("scripted", u.Model);
            Assert.Equal(123, u.InputTokens);
            Assert.Equal(45, u.OutputTokens);
            Assert.Equal(1, u.Calls);
        });
        Assert.Equal(new UsageTotals(4, 100 + 246, 50 + 90), state.Usage);
    }

    // ---- Errors ----

    [Theory]
    [InlineData("rate-limited")]
    [InlineData("failed")]
    [InlineData("challenge")]
    [InlineData("model-output")]
    public async Task A_service_failure_for_one_section_drops_it_and_the_others_carry_on(string kind)
    {
        using var h = new Harness();
        h.Overrides["writer"] = m => IsSection(m, "Diving")
            ? throw (kind switch
            {
                "rate-limited" => new RateLimitedException("model", null, "SERVER-WORDS slow down"),
                "challenge" => new ChallengeDetectedException("model", "SERVER-WORDS check"),
                "model-output" => new ModelOutputException("write", "The model's answer could not be used."),
                _ => (Exception)new ServiceFailedException("model", "SERVER-WORDS broke"),
            })
            : ScriptedChatClient.Text(ScriptedResearch.SectionText);

        var (state, events) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));

        Assert.Equal(["Colonies"], state.Sections.Select(s => s.Title));
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "write-0" && c.Text.Contains("dropped", StringComparison.Ordinal));
        Assert.DoesNotContain(events.Where(e => e is not ITransientEvent), e => JsonSerializer.Serialize(e, GannetJson.Options).Contains("SERVER-WORDS", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auth")]
    [InlineData("quota")]
    public async Task A_key_or_quota_failure_stops_the_step_and_no_further_section_is_started(string kind)
    {
        using var h = new Harness();
        h.Overrides["writer"] = _ => throw (kind == "auth"
            ? new AuthRequiredException("model", "The model needs a key.")
            : (Exception)new QuotaExhaustedException("model", "The model's quota is spent."));
        var context = SearchSessionTests.Rebuild(h.Context, concurrency: 1);

        if (kind == "auth")
        {
            await Assert.ThrowsAsync<AuthRequiredException>(() => h.RunStepAsync(new WriteExecutor(context), WithSections(Ready(h), 3)));
        }
        else
        {
            await Assert.ThrowsAsync<QuotaExhaustedException>(() => h.RunStepAsync(new WriteExecutor(context), WithSections(Ready(h), 3)));
        }

        Assert.Single(h.Model.Calls);
        Assert.Single(h.AllEvents.OfType<SectionStarted>());
    }

    [Fact]
    public async Task A_key_failure_with_sections_in_flight_still_throws_the_key_failure()
    {
        using var h = new Harness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            if (Interlocked.Increment(ref started) == 3)
            {
                throw new AuthRequiredException("model", "The model needs a key.");
            }

            await release.Task.WaitAsync(ct);
            return ScriptedChatClient.Text(ScriptedResearch.SectionText);
        });
        var context = SearchSessionTests.Rebuild(h.Context, main: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: 3);

        await Assert.ThrowsAsync<AuthRequiredException>(() => h.RunStepAsync(new WriteExecutor(context), WithSections(Ready(h), 3)));
        release.TrySetResult();
    }

    [Fact]
    public async Task An_unrecognised_exception_in_one_worker_cancels_its_siblings_and_starts_no_more()
    {
        using var h = new Harness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var cancelled = 0;
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            if (Interlocked.Increment(ref started) == 3)
            {
                throw new InvalidOperationException("a bug");
            }

            try
            {
                await release.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelled);
                throw;
            }

            return ScriptedChatClient.Text(ScriptedResearch.SectionText);
        });
        var context = SearchSessionTests.Rebuild(h.Context, main: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: 3);

        // The release is never set, so a sibling that is not cancelled would hang: the limit only ends a hung test.
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunStepAsync(new WriteExecutor(context), WithSections(Ready(h), 5)).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(2, Volatile.Read(ref cancelled));
        Assert.Equal(3, Volatile.Read(ref started));
    }

    [Fact]
    public async Task An_unrecognised_exception_from_the_model_fails_the_step()
    {
        using var h = new Harness();
        h.Overrides["writer"] = _ => throw new InvalidOperationException("a bug");

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunStepAsync(new WriteExecutor(h.Context), Ready(h)));
    }

    // The workflow does not hand the caller's token to an executor, so this runs the executor under a wrapper that gives it
    // the test's own token, which is what a real caller's cancel looks like to it.
    private sealed class WithToken(Executor<ResearchState, ResearchState> inner, CancellationToken token) : Executor<ResearchState, ResearchState>("with-token")
    {
        public override ValueTask<ResearchState> HandleAsync(ResearchState message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            inner.HandleAsync(message, context, token);
    }

    [Fact]
    public async Task A_caller_cancel_in_the_middle_of_a_section_passes_through_and_is_not_a_section_failure()
    {
        using var h = new Harness();
        using var cancel = new CancellationTokenSource();
        var client = new ScriptedChatClient((_, _, ct) =>
        {
            cancel.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ScriptedChatClient.Text(ScriptedResearch.SectionText));
        });
        var context = SearchSessionTests.Rebuild(h.Context, main: new ModelHandle("cancelling", client, new ModelCapabilities(32768, true)), concurrency: 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunStepAsync(new WithToken(new WriteExecutor(context), cancel.Token), Ready(h)));

        Assert.Single(client.Calls);
        Assert.DoesNotContain(h.AllEvents.OfType<ChatEntry>(), c => c.Text.Contains("dropped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_every_section_is_dropped_assemble_stops_the_run_with_its_own_message()
    {
        using var h = new Harness();
        h.Overrides["writer"] = _ => throw new ServiceFailedException("model", "SERVER-WORDS broke");

        var (written, _) = await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h));
        Assert.Empty(written.Sections);

        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new AssembleExecutor(h.Context), written));
        Assert.Equal("assemble", error.Step);
        Assert.DoesNotContain("SERVER-WORDS", error.Message, StringComparison.Ordinal);
    }

    // ---- Concurrency ----

    [Theory]
    [InlineData(10, 3)]
    [InlineData(2, 2)]
    [InlineData(0, 1)]
    public async Task At_most_three_sections_and_never_more_than_the_run_concurrency_are_written_at_once(int concurrency, int expected)
    {
        using var h = new Harness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedExpected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var beyondLimit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = 0;
        var peak = 0;
        var total = 0;
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            var now = Interlocked.Increment(ref current);
            if (Interlocked.Increment(ref total) > expected)
            {
                // A worker beyond the limit has started while the first ones are still held at the gate.
                beyondLimit.TrySetResult();
            }

            int seen;
            do
            {
                seen = Volatile.Read(ref peak);
            }
            while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);

            // Counted in the peak first, so a test that wakes on this sees it.
            if (now >= expected)
            {
                reachedExpected.TrySetResult();
            }

            try
            {
                await gate.Task.WaitAsync(ct);
                return ScriptedChatClient.Text(ScriptedResearch.SectionText);
            }
            finally
            {
                Interlocked.Decrement(ref current);
            }
        });
        var budget = h.Context.Budget with { MaxSections = 6 };
        var context = SearchSessionTests.Rebuild(h.Context, budget: budget, main: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: concurrency);

        var step = h.RunStepAsync(new WriteExecutor(context), WithSections(Ready(h), 5));
        await reachedExpected.Task;

        // The first workers are blocked on the gate, so a worker beyond the limit has no slot and has not started.
        // A few turns on the scheduler give one that wrongly has a slot the chance to reach the model (this is not a wait on the clock).
        for (var turn = 0; turn < 2000; turn++)
        {
            await Task.Yield();
        }

        Assert.False(beyondLimit.Task.IsCompleted);
        Assert.Equal(expected, Volatile.Read(ref peak));
        Assert.Equal(expected, Volatile.Read(ref total));
        gate.TrySetResult();
        var (state, events) = await step;

        // Releasing the gate frees the slots, so every other worker starts and finishes.
        Assert.True(beyondLimit.Task.IsCompleted);
        Assert.Equal(expected, Volatile.Read(ref peak));
        Assert.Equal(5, Volatile.Read(ref total));
        Assert.Equal(5, events.OfType<SectionStarted>().Count());
        Assert.Equal(5, state.Sections.Count);
    }

    // ---- Assemble ----

    [Fact]
    public async Task Assemble_numbers_citations_and_yields_the_report()
    {
        using var h = new Harness();
        var written = (await h.RunStepAsync(new WriteExecutor(h.Context), Ready(h))).Output;

        var (state, events) = await h.RunStepAsync(new AssembleExecutor(h.Context), written);

        Assert.NotNull(state.Report);
        Assert.DoesNotContain("[S", state.Report.Markdown, StringComparison.Ordinal);
        Assert.Contains("[1]", state.Report.Markdown, StringComparison.Ordinal);
        Assert.Equal(2, state.Report.References.Count);
        Assert.Contains(events, e => e is ReportReady);
    }

    private static readonly string Filler = string.Join(' ', Enumerable.Repeat("gannets are large white seabirds with black wingtips", 5));

    [Fact]
    public async Task Assemble_numbers_citations_in_the_order_they_first_appear_and_reports_what_it_made()
    {
        using var h = new Harness();
        var state = Ready(h) with
        {
            Sections =
            [
                new ReportSection("Colonies", $"{Filler} They nest in colonies [S2].\n\n{Filler} They dive from height [S1]."),
                new ReportSection("Diving", $"{Filler} No source is named here."),
            ],
        };

        var (done, events) = await h.RunStepAsync(new AssembleExecutor(h.Context), state);

        var report = done.Report!;
        Assert.True(report.Markdown.IndexOf("[1]", StringComparison.Ordinal) < report.Markdown.IndexOf("[2]", StringComparison.Ordinal));
        Assert.Equal([new SourceId(2), new SourceId(1)], report.References.Select(r => r.Source));
        Assert.Equal([1, 2], report.References.Select(r => r.Number));
        Assert.Equal(2.0 / 3, report.CitationCoverage, 6);
        var ready = Assert.Single(events.OfType<ReportReady>());
        Assert.Equal(2, ready.References);
        Assert.Equal(report.CitationCoverage, ready.CitationCoverage);
    }

    [Fact]
    public async Task Assemble_without_a_plan_is_a_programming_error()
    {
        using var h = new Harness();
        var noPlan = Ready(h) with { Plan = null };

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunStepAsync(new AssembleExecutor(h.Context), noPlan));
    }

    [Fact]
    public async Task A_report_under_500_characters_stops_the_run()
    {
        using var h = new Harness();
        var tiny = Ready(h) with { Sections = [new ReportSection("Diving", "Short [S1].")] };
        var error = await Assert.ThrowsAsync<ResearchGuardException>(() => h.RunStepAsync(new AssembleExecutor(h.Context), tiny));
        Assert.Equal("assemble", error.Step);
        Assert.Contains("500 characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_executor_ids_are_fixed()
    {
        using var h = new Harness();
        Assert.Equal("write", new WriteExecutor(h.Context).Id);
        Assert.Equal("assemble", new AssembleExecutor(h.Context).Id);
    }
}
