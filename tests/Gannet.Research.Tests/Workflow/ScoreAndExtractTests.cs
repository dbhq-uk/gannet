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

public class ScoreAndExtractTests
{
    private static async Task<ResearchState> SearchedAsync(Harness h)
    {
        var planned = (await h.RunStepAsync(new PlanExecutor(h.Context), h.Initial)).Output;
        return (await h.RunStepAsync(new FixedSearchExecutor(h.Context), planned)).Output;
    }

    private static async Task<ResearchState> ScoredAsync(Harness h) =>
        (await h.RunStepAsync(new ScoreExecutor(h.Context), await SearchedAsync(h))).Output;

    private static Source Src(int n, bool pageRead = false, bool included = true) =>
        new(new SourceId(n), new Uri($"https://s{n}.example/p"), $"Title {n}", "fake", "q", 0)
        {
            Included = included,
            PageRead = pageRead,
            Reader = pageRead ? "builtin" : null,
            Score = new SourceScore(55, CredibilityLevel.Medium, ["HTTPS"]),
        };

    /// <summary>A state with sources S1..Sn, each with its page read and held in the context, so extraction needs no search.</summary>
    private static ResearchState WithPages(Harness h, RunContext context, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            context.StorePage(new SourceId(i), $"Page body {i}.");
        }

        return h.Initial with { Sources = [.. Enumerable.Range(1, count).Select(i => Src(i, pageRead: true))] };
    }

    private static string Findings(params string[] findings) => JsonSerializer.Serialize(new { findings });

    private static ChatResponse For(IReadOnlyList<ChatMessage> messages, string text) =>
        ScriptedChatClient.UserText(messages).Contains(text, StringComparison.Ordinal) ? ScriptedChatClient.Text("this is not json") : ScriptedChatClient.Text(Findings("ok"));

    private static async Task<List<string>> FindingsOfAsync(Harness h, params string[] answer)
    {
        h.Overrides["extractor"] = _ => ScriptedChatClient.Text(Findings(answer));
        var (state, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), WithPages(h, h.Context, 1));
        return [.. state.Findings.Select(f => f.Text)];
    }

    // ---- Score ----

    [Fact]
    public async Task Score_marks_sources_against_the_minimum_and_never_removes_one()
    {
        using var h = new Harness();
        var searched = await SearchedAsync(h);
        var strict = SearchSessionTests.Rebuild(h.Context, budget: h.Context.Budget with { MinCredibility = 60 });

        var (state, events) = await h.RunStepAsync(new ScoreExecutor(strict), searched);

        Assert.Equal(searched.Sources.Select(s => s.Id), state.Sources.Select(s => s.Id));
        Assert.All(state.Sources, s => Assert.Equal(55, s.Score!.Value));
        Assert.All(state.Sources, s => Assert.False(s.Included));
        Assert.Equal(3, events.Count(e => e is SourceScored { Included: false, Score: 55 }));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Theory]
    [InlineData(55, true)]
    [InlineData(54, true)]
    [InlineData(56, false)]
    public async Task A_source_is_included_at_or_above_the_minimum(int minimum, bool included)
    {
        using var h = new Harness();
        var context = SearchSessionTests.Rebuild(h.Context, budget: h.Context.Budget with { MinCredibility = minimum });

        var (state, _) = await h.RunStepAsync(new ScoreExecutor(context), await SearchedAsync(h));

        Assert.All(state.Sources, s => Assert.Equal(included, s.Included));
    }

    [Fact]
    public async Task Score_leaves_a_scored_source_alone_and_scores_only_the_new_ones()
    {
        using var h = new Harness();
        var scored = await ScoredAsync(h);
        var later = scored with { Sources = [.. scored.Sources, new Source(new SourceId(4), new Uri("https://d.example/x"), "New", "fake", "q", 1)] };

        var (state, events) = await h.RunStepAsync(new ScoreExecutor(h.Context), later);

        Assert.Equal(scored.Sources, state.Sources.Take(3));
        Assert.Equal(55, state.Sources[3].Score!.Value);
        Assert.Equal(new SourceId(4), Assert.Single(events.OfType<SourceScored>()).Source);
    }

    [Fact]
    public async Task Score_is_deterministic_over_the_same_state()
    {
        using var h = new Harness();
        var searched = await SearchedAsync(h);

        var (first, firstEvents) = await h.RunStepAsync(new ScoreExecutor(h.Context), searched);
        var (second, secondEvents) = await h.RunStepAsync(new ScoreExecutor(h.Context), searched);

        Assert.Equal(first.Sources, second.Sources);
        Assert.Equal(
            firstEvents.OfType<SourceScored>().Select(e => (e.Source, e.Score, e.Level, e.Included, string.Join("|", e.Rules))),
            secondEvents.OfType<SourceScored>().Select(e => (e.Source, e.Score, e.Level, e.Included, string.Join("|", e.Rules))));
    }

    [Fact]
    public async Task Score_with_nothing_to_score_changes_nothing()
    {
        using var h = new Harness();

        var (state, events) = await h.RunStepAsync(new ScoreExecutor(h.Context), h.Initial);

        Assert.Empty(state.Sources);
        Assert.Empty(events);
    }

    // ---- Extract ----

    [Fact]
    public async Task Extract_gives_each_included_source_its_findings()
    {
        using var h = new Harness();
        var scored = await ScoredAsync(h);

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), scored);

        Assert.Equal(3, state.Findings.Count);
        Assert.Contains(state.Findings, f => f.Source == new SourceId(1) && f.Text == "Finding from Diving.");
        Assert.All(state.Sources, s => Assert.True(s.Extracted));
        Assert.Equal(3, events.Count(e => e is FindingsExtracted));
        Assert.Equal(3, events.Count(e => e is ModelUsage { Step: "extract" }));
        Assert.Equal(3, events.OfType<ChatEntryLive>().Count(c => c.Lane == ChatLane.Read));
        Assert.DoesNotContain(events.OfType<ChatEntry>(), c => c.Text.Contains("Text of https://", StringComparison.Ordinal));
        Assert.Equal(3, events.OfType<ChatEntry>().Count(c => c.Lane == ChatLane.Read && c.Kind == ChatEntryKind.Reply));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task Extract_skips_excluded_and_already_extracted_sources()
    {
        using var h = new Harness();
        var state = WithPages(h, h.Context, 3) with
        {
            Sources = [Src(1, pageRead: true) with { Included = false }, Src(2, pageRead: true) with { Extracted = true, ExtractedFromPage = true }, Src(3, pageRead: true)],
        };

        var (after, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        Assert.Equal([new SourceId(3)], after.Findings.Select(f => f.Source));
        Assert.Single(h.Model.Calls);
        Assert.Equal(new SourceId(3), Assert.Single(events.OfType<FindingsExtracted>()).Source);
        Assert.False(after.Sources[0].Extracted);
        Assert.Equal(3, after.Sources.Count);
    }

    [Fact]
    public async Task Extract_keeps_the_findings_it_already_had_and_orders_the_new_ones_by_source()
    {
        using var h = new Harness();
        var old = new Finding(new SourceId(9), "Old finding.");
        var state = WithPages(h, h.Context, 3) with { Findings = [old] };

        var (after, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        Assert.Equal([old.Source, new SourceId(1), new SourceId(2), new SourceId(3)], after.Findings.Select(f => f.Source));
    }

    [Fact]
    public async Task Extract_reads_pages_again_after_a_resume_through_the_session_and_does_not_charge_the_budget()
    {
        using var h = new Harness();
        var scored = await ScoredAsync(h);
        var fresh = SearchSessionTests.Rebuild(h.Context);   // a new process: no page text in memory

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(fresh), scored);

        Assert.Equal(3, state.Findings.Count);
        Assert.Equal(6, h.Reader.Calls);                     // 3 in the first search, 3 again after the "resume"
        Assert.Equal(scored.PagesRead, state.PagesRead);     // the free re-read of a page already paid for
        Assert.Equal(scored.Sources.Select(s => s.Id), state.Sources.Select(s => s.Id));
        Assert.Equal(3, events.Count(e => e is PageRead));
        Assert.All(state.Sources, s => Assert.True(s.PageRead));
        Assert.True(fresh.TryGetPage(new SourceId(1), out _));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Fact]
    public async Task A_resumed_page_is_read_again_even_when_the_page_budget_is_spent()
    {
        using var h = new Harness();
        var scored = await ScoredAsync(h);
        var spent = scored with { PagesRead = h.Context.Budget.MaxPages };
        var fresh = SearchSessionTests.Rebuild(h.Context);

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(fresh), spent);

        Assert.Equal(3, state.Findings.Count);
        Assert.Equal(h.Context.Budget.MaxPages, state.PagesRead);
        Assert.Equal(3, events.Count(e => e is PageRead));
        Assert.Equal(scored.Sources.Select(s => s.Id), state.Sources.Select(s => s.Id));
    }

    [Fact]
    public async Task A_resumed_source_whose_page_cannot_be_read_again_has_no_text_and_no_model_call()
    {
        using var h = new Harness();
        var failing = SearchSessionTests.Rebuild(h.Context, readers: new ReaderChain([new FakePageReader("builtin", _ => throw new ChallengeDetectedException("builtin", "The site asked for a human check."))]));
        var state = h.Initial with { Sources = [Src(1, pageRead: true)], PagesRead = 1 };

        var (after, events) = await h.RunStepAsync(new ExtractExecutor(failing), state);

        Assert.Empty(h.Model.Calls);
        Assert.Empty(after.Findings);
        Assert.True(after.Sources.Single().Extracted);
        Assert.Equal(1, after.PagesRead);
        Assert.Single(events.OfType<PageReadFailed>());
        Assert.Empty(Assert.Single(events.OfType<FindingsExtracted>()).Findings);
    }

    [Fact]
    public async Task The_model_gets_the_page_never_the_snippet_and_a_source_with_only_a_search_result_gets_no_call()
    {
        using var h = new Harness();
        h.Context.StorePage(new SourceId(1), "Page body one.");
        h.Context.StoreSnippet(new SourceId(1), "Snippet body one.");
        h.Context.StoreSnippet(new SourceId(2), "Snippet body two.");
        var state = h.Initial with { Sources = [Src(1, pageRead: true), Src(2)] };

        var (after, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        var user = ScriptedChatClient.UserText(Assert.Single(h.Model.Calls));
        Assert.Contains("Page body one.", user, StringComparison.Ordinal);
        Assert.DoesNotContain("Snippet body", user, StringComparison.Ordinal);
        Assert.All(after.Findings, f => Assert.Equal(new SourceId(1), f.Source));
        Assert.Equal(new SourceId(1), Assert.Single(events.OfType<FindingsExtracted>()).Source);
        Assert.Equal(0, h.Reader.Calls);   // the step does not read pages: what to read is the search step's choice
    }

    [Fact]
    public async Task A_source_whose_page_was_not_read_stays_unextracted_so_a_later_read_is_extracted()
    {
        using var h = new Harness();
        h.Context.StoreSnippet(new SourceId(1), "Snippet body one.");
        var state = h.Initial with { Sources = [Src(1)] };

        var (first, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        Assert.Empty(h.Model.Calls);
        Assert.Empty(first.Findings);
        Assert.False(first.Sources.Single().Extracted);
        Assert.Empty(events.OfType<FindingsExtracted>());
        Assert.Empty(events.OfType<ModelUsage>());

        // A later round reads the page: the next extract step takes it.
        h.Context.StorePage(new SourceId(1), "Page body one.");
        var read = first with { Sources = [first.Sources.Single() with { PageRead = true, Reader = "builtin" }], PagesRead = 1 };
        var (second, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), read);

        Assert.Contains("Page body one.", ScriptedChatClient.UserText(Assert.Single(h.Model.Calls)), StringComparison.Ordinal);
        Assert.True(second.Sources.Single().Extracted);
        Assert.NotEmpty(second.Findings);
    }

    [Fact]
    public async Task A_source_extracted_by_1_0_0_is_extracted_again_from_its_page_and_its_old_findings_are_replaced()
    {
        // 1.0.0 marked a source extracted even when its findings came from the snippet, and did not record which.
        using var h = new Harness();
        h.Overrides["extractor"] = _ => ScriptedChatClient.Text(Findings("From the page."));
        h.Context.StorePage(new SourceId(1), "Page body one.");
        var state = h.Initial with
        {
            Sources = [Src(1, pageRead: true) with { Extracted = true }],
            Findings = [new Finding(new SourceId(1), "From the snippet.")],
        };

        var (after, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        Assert.Contains("Page body one.", ScriptedChatClient.UserText(Assert.Single(h.Model.Calls)), StringComparison.Ordinal);
        Assert.Equal(["From the page."], after.Findings.Select(f => f.Text));
        Assert.True(after.Sources.Single().ExtractedFromPage);
    }

    [Fact]
    public async Task Findings_saved_by_1_0_0_for_an_interrupted_extract_are_not_reused()
    {
        // A 1.0.0 progress piece has no FromPage mark, because its findings may have come from a snippet.
        var blobs = new InMemoryBlobStore();
        await blobs.PutAsync("checkpoints/r_testtesttest/progress/findings-1.json", """{"url":"https://s1.example/p","findings":["From the snippet."]}"""u8.ToArray(), CancellationToken.None);
        using var h = new Harness(progressStore: blobs);
        h.Overrides["extractor"] = _ => ScriptedChatClient.Text(Findings("From the page."));
        h.Context.StorePage(new SourceId(1), "Page body one.");
        var state = h.Initial with { Sources = [Src(1, pageRead: true)] };

        var (after, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        Assert.Single(h.Model.Calls);
        Assert.Equal(["From the page."], after.Findings.Select(f => f.Text));

        // The piece saved now carries the mark, so a second resume reuses it with no model call.
        using var again = new Harness(progressStore: blobs);
        var (resumed, _) = await again.RunStepAsync(new ExtractExecutor(again.Context), again.Initial with { Sources = [Src(1, pageRead: true)] });
        Assert.Empty(again.Model.Calls);
        Assert.Equal(["From the page."], resumed.Findings.Select(f => f.Text));
    }

    [Fact]
    public async Task The_text_the_model_gets_is_cut_to_what_fits_and_never_in_the_middle_of_a_pair()
    {
        using var h = new Harness(capabilities: new ModelCapabilities(1, true));   // room for the 1000-character minimum
        h.Context.StorePage(new SourceId(1), new string('a', 999) + "\U0001F600" + "tail");
        var state = h.Initial with { Sources = [Src(1, pageRead: true)] };

        await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        var user = ScriptedChatClient.UserText(Assert.Single(h.Model.Calls));
        Assert.Contains(new string('a', 999), user, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 1000), user, StringComparison.Ordinal);
        Assert.DoesNotContain("tail", user, StringComparison.Ordinal);
        Assert.All(user, c => Assert.False(char.IsSurrogate(c)));
    }

    [Fact]
    public async Task The_chat_saves_a_gannet_worded_line_for_the_page_never_the_text()
    {
        using var h = new Harness();
        h.Context.StorePage(new SourceId(1), "Page body one.");
        h.Context.StorePage(new SourceId(2), "Page body two.");
        var state = h.Initial with { Sources = [Src(1, pageRead: true), Src(2, pageRead: true)] };

        var (_, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), state);

        var inputs = events.OfType<ChatEntry>().Where(c => c.Kind == ChatEntryKind.Input).Select(c => c.Text).ToList();
        Assert.Contains("S1 Title 1: page text (14 characters); page text not kept", inputs);
        Assert.Contains("S2 Title 2: page text (14 characters); page text not kept", inputs);
        Assert.Contains(events.OfType<ChatEntryLive>(), c => c.Kind == ChatEntryKind.Input && c.Text.Contains("Page body one.", StringComparison.Ordinal));
        Assert.All(events.OfType<ChatEntry>(), c => Assert.DoesNotContain("body", c.Text, StringComparison.Ordinal));
        Assert.Equal(2, events.OfType<ChatEntry>().Count(c => c.Kind == ChatEntryKind.Instructions && c.Lane == ChatLane.Read));
        Assert.Equal(["read-S1", "read-S2"], events.OfType<ChatEntry>().Select(c => c.Chat).Distinct().Order());
    }

    // ---- Findings ----

    [Fact]
    public async Task A_finding_is_one_clean_line_and_empty_ones_are_dropped()
    {
        using var h = new Harness();

        var findings = await FindingsOfAsync(h, "  Line one\nwith a break ", "Bid\u202Ei bad\u0000 x", string.Empty, "   ", "\u202E");

        Assert.Equal(["Line one with a break", "Bidi bad x"], findings);
    }

    [Fact]
    public async Task A_finding_is_cut_to_300_characters_and_never_in_the_middle_of_a_pair()
    {
        using var h = new Harness();

        var findings = await FindingsOfAsync(h, new string('a', 400), new string('b', 299) + "\U0001F600" + "more");

        Assert.Equal(new string('a', 300), findings[0]);
        Assert.Equal(new string('b', 299), findings[1]);
    }

    [Fact]
    public async Task Repeated_findings_for_one_source_are_kept_once_in_any_case()
    {
        using var h = new Harness();

        var findings = await FindingsOfAsync(h, "Same fact.", "same FACT.", "Same\nfact.", "Other fact.");

        Assert.Equal(["Same fact.", "Other fact."], findings);
    }

    [Fact]
    public async Task The_same_finding_from_two_sources_is_kept_for_both()
    {
        using var h = new Harness();
        h.Overrides["extractor"] = _ => ScriptedChatClient.Text(Findings("Shared fact."));

        var (state, _) = await h.RunStepAsync(new ExtractExecutor(h.Context), WithPages(h, h.Context, 2));

        Assert.Equal([new SourceId(1), new SourceId(2)], state.Findings.Select(f => f.Source));
    }

    [Fact]
    public async Task At_most_eight_findings_are_kept_per_source_and_repeats_do_not_use_up_places()
    {
        using var h = new Harness();
        string[] answer = ["f0", "F0", "f0", .. Enumerable.Range(1, 11).Select(i => $"f{i}")];

        var findings = await FindingsOfAsync(h, answer);

        Assert.Equal(["f0", "f1", "f2", "f3", "f4", "f5", "f6", "f7"], findings);
    }

    [Fact]
    public async Task The_event_carries_the_findings_that_were_kept()
    {
        using var h = new Harness();
        h.Overrides["extractor"] = _ => ScriptedChatClient.Text(Findings("One.", "one.", "Two."));

        var (_, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), WithPages(h, h.Context, 1));

        Assert.Equal(["One.", "Two."], Assert.Single(events.OfType<FindingsExtracted>()).Findings);
    }

    // ---- Errors ----

    [Fact]
    public async Task One_bad_answer_does_not_stop_the_run()
    {
        using var h = new Harness();
        h.Overrides["extractor"] = m => For(m, "Diving");
        var scored = await ScoredAsync(h);

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), scored);

        Assert.Equal(2, state.Findings.Count);
        Assert.True(state.Sources.Single(s => s.Id == new SourceId(1)).Extracted);
        Assert.Empty(events.OfType<FindingsExtracted>().Single(e => e.Source == new SourceId(1)).Findings);
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "read-S1" && c.Kind == ChatEntryKind.Note && c.Text.Contains("no findings", StringComparison.Ordinal));
        Harness.AssertNoSentinelSaved(events, state);
    }

    [Theory]
    [InlineData("rate-limited")]
    [InlineData("failed")]
    [InlineData("challenge")]
    public async Task A_rate_limit_or_a_service_failure_gives_that_source_no_findings_and_the_step_carries_on(string kind)
    {
        using var h = new Harness();
        h.Overrides["extractor"] = m => ScriptedChatClient.UserText(m).Contains("Title 1", StringComparison.Ordinal)
            ? throw (kind switch
            {
                "rate-limited" => new RateLimitedException("model", null, "SERVER-WORDS slow down"),
                "challenge" => new ChallengeDetectedException("model", "SERVER-WORDS check"),
                _ => (Exception)new ServiceFailedException("model", "SERVER-WORDS broke"),
            })
            : ScriptedChatClient.Text(Findings("ok"));

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), WithPages(h, h.Context, 3));

        Assert.Equal([new SourceId(2), new SourceId(3)], state.Findings.Select(f => f.Source));
        Assert.All(state.Sources, s => Assert.True(s.Extracted));
        Assert.Empty(events.OfType<FindingsExtracted>().Single(e => e.Source == new SourceId(1)).Findings);
        Assert.Contains(events.OfType<ChatEntry>(), c => c.Chat == "read-S1" && c.Text.Contains(kind, StringComparison.Ordinal));
        Assert.DoesNotContain(events.Where(e => e is not ITransientEvent), e => JsonSerializer.Serialize(e, GannetJson.Options).Contains("SERVER-WORDS", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auth")]
    [InlineData("quota")]
    public async Task A_key_or_quota_failure_stops_the_step_and_no_further_source_is_tried(string kind)
    {
        using var h = new Harness();
        h.Overrides["extractor"] = _ => throw (kind == "auth"
            ? new AuthRequiredException("model", "The model needs a key.")
            : (Exception)new QuotaExhaustedException("model", "The model's quota is spent."));
        var context = SearchSessionTests.Rebuild(h.Context, concurrency: 1);

        if (kind == "auth")
        {
            await Assert.ThrowsAsync<AuthRequiredException>(() => h.RunStepAsync(new ExtractExecutor(context), WithPages(h, context, 3)));
        }
        else
        {
            await Assert.ThrowsAsync<QuotaExhaustedException>(() => h.RunStepAsync(new ExtractExecutor(context), WithPages(h, context, 3)));
        }

        Assert.Single(h.Model.Calls);
        Assert.Empty(h.AllEvents.OfType<FindingsExtracted>());
    }

    [Fact]
    public async Task A_key_failure_with_calls_in_flight_still_throws_the_key_failure()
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
            return ScriptedChatClient.Text(Findings("ok"));
        });
        var context = SearchSessionTests.Rebuild(h.Context, fast: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: 3);

        await Assert.ThrowsAsync<AuthRequiredException>(() => h.RunStepAsync(new ExtractExecutor(context), WithPages(h, context, 3)));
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

            return ScriptedChatClient.Text(Findings("ok"));
        });
        var context = SearchSessionTests.Rebuild(h.Context, fast: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: 3);

        // The release is never set, so a sibling that is not cancelled would hang: the limit only ends a hung test.
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunStepAsync(new ExtractExecutor(context), WithPages(h, context, 5)).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(2, Volatile.Read(ref cancelled));
        Assert.Equal(3, Volatile.Read(ref started));
    }

    [Fact]
    public async Task An_unrecognised_exception_from_the_model_fails_the_step()
    {
        using var h = new Harness();
        h.Overrides["extractor"] = _ => throw new InvalidOperationException("a bug");

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunStepAsync(new ExtractExecutor(h.Context), WithPages(h, h.Context, 2)));

        Assert.Empty(h.AllEvents.OfType<FindingsExtracted>());
    }

    // The workflow does not hand the caller's token to an executor (a run's token only stops the watching), so this runs the
    // executor under a wrapper that gives it the test's own token, which is what a real caller's cancel looks like to it.
    private sealed class WithToken(Executor<ResearchState, ResearchState> inner, CancellationToken token) : Executor<ResearchState, ResearchState>("with-token")
    {
        public override ValueTask<ResearchState> HandleAsync(ResearchState message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            inner.HandleAsync(message, context, token);
    }

    [Fact]
    public async Task A_caller_cancel_in_the_middle_of_the_step_passes_through_and_is_not_a_source_failure()
    {
        using var h = new Harness();
        using var cancel = new CancellationTokenSource();
        var client = new ScriptedChatClient((_, _, ct) =>
        {
            cancel.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ScriptedChatClient.Text(Findings("ok")));
        });
        var context = SearchSessionTests.Rebuild(h.Context, fast: new ModelHandle("cancelling", client, new ModelCapabilities(32768, true)), concurrency: 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunStepAsync(new WithToken(new ExtractExecutor(context), cancel.Token), WithPages(h, context, 3)));

        Assert.Single(client.Calls);
        Assert.Empty(h.AllEvents.OfType<FindingsExtracted>());
        Assert.DoesNotContain(h.AllEvents.OfType<ChatEntry>(), c => c.Text.Contains("no findings", StringComparison.Ordinal));
    }

    // ---- Usage ----

    [Fact]
    public async Task Every_call_reports_its_tokens_once_and_state_usage_matches_the_events()
    {
        using var h = new Harness();
        var scored = await ScoredAsync(h);
        var planCalls = scored.Usage;
        h.Overrides["extractor"] = m => ScriptedChatClient.UserText(m).Contains("Diving", StringComparison.Ordinal)
            ? ScriptedChatClient.Text("not json", 11, 3)    // answer, then the repair is also not json
            : ScriptedChatClient.Text(Findings("ok"), 20, 8);

        var (state, events) = await h.RunStepAsync(new ExtractExecutor(h.Context), scored);

        var usage = events.OfType<ModelUsage>().Where(u => u.Step == "extract").ToList();
        Assert.Equal(4, usage.Count);                                     // S1 answer + repair, S2, S3
        Assert.Equal(2, usage.Count(u => u.InputTokens == 11 && u.OutputTokens == 3));
        Assert.All(usage, u => Assert.Equal(1, u.Calls));
        Assert.Equal(planCalls.Calls + 4, state.Usage.Calls);
        Assert.Equal(planCalls.InputTokens + usage.Sum(u => u.InputTokens), state.Usage.InputTokens);
        Assert.Equal(planCalls.OutputTokens + usage.Sum(u => u.OutputTokens), state.Usage.OutputTokens);
    }

    // ---- Concurrency ----

    [Fact]
    public async Task At_most_the_run_concurrency_extract_calls_are_in_flight()
    {
        using var h = new Harness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = 0;
        var peak = 0;
        var total = 0;
        var client = new ScriptedChatClient(async (_, _, ct) =>
        {
            var now = Interlocked.Increment(ref current);
            Interlocked.Increment(ref total);

            int seen;
            do
            {
                seen = Volatile.Read(ref peak);
            }
            while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);

            // Counted in the peak first, so a test that wakes on this sees it.
            if (now >= 2)
            {
                reachedTwo.TrySetResult();
            }

            try
            {
                await gate.Task.WaitAsync(ct);
                return ScriptedChatClient.Text(Findings("ok"));
            }
            finally
            {
                Interlocked.Decrement(ref current);
            }
        });
        var context = SearchSessionTests.Rebuild(h.Context, fast: new ModelHandle("gated", client, new ModelCapabilities(32768, true)), concurrency: 2);

        var step = h.RunStepAsync(new ExtractExecutor(context), WithPages(h, context, 5));
        await reachedTwo.Task;
        for (var i = 0; i < 300; i++)
        {
            await Task.Yield();
        }

        Assert.Equal(2, Volatile.Read(ref peak));
        Assert.Equal(2, Volatile.Read(ref total));       // the other three are queued, not started
        gate.TrySetResult();
        var (state, _) = await step;

        Assert.Equal(2, Volatile.Read(ref peak));
        Assert.Equal(5, Volatile.Read(ref total));
        Assert.Equal(5, state.Findings.Count);
    }

    [Fact]
    public void The_executor_ids_are_fixed()
    {
        using var h = new Harness();
        Assert.Equal("score", new ScoreExecutor(h.Context).Id);
        Assert.Equal("extract", new ExtractExecutor(h.Context).Id);
    }
}
