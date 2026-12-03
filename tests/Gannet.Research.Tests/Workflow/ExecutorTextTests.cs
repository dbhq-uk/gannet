using Gannet.Core.Domain;
using Gannet.Core.Models;
using Gannet.Research.Workflow;
using Gannet.Research.Workflow.Executors;
using Gannet.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Gannet.Research.Tests.Workflow;

public class ExecutorTextTests
{
    private static Source Src(int n, string title, int score, bool included = true) =>
        new(new SourceId(n), new Uri($"https://s{n}.example/"), title, "fake", "q", 0)
        {
            Included = included,
            PageRead = true,
            ExtractedFromPage = true,
            Score = new SourceScore(score, CredibilityLevel.Medium, []),
        };

    [Fact]
    public void Bullets_lists_each_item_and_marks_an_empty_list()
    {
        Assert.Equal("- a\n- b", ExecutorText.Bullets(["a", "b"]));
        Assert.Equal("- (none)", ExecutorText.Bullets([]));
    }

    [Fact]
    public void Today_is_the_run_clock_in_words()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 22, 9, 0, 0, TimeSpan.Zero));
        Assert.Equal("22 October 2026", ExecutorText.Today(time));
    }

    [Fact]
    public void Characters_for_leaves_room_for_the_reserve_and_never_goes_below_a_floor()
    {
        var big = new ModelHandle("m", new ScriptedChatClient((_, _) => ScriptedChatClient.Text("x")), new ModelCapabilities(10_000, true));
        Assert.Equal((10_000 - 2_000) * 3, ExecutorText.CharactersFor(big, 2_000));
        Assert.Equal(1000, ExecutorText.CharactersFor(big, 20_000));
    }

    [Fact]
    public void Findings_are_grouped_by_source_most_credible_first_and_only_for_included_sources()
    {
        using var h = new Harness();
        var state = h.Initial with
        {
            Sources = [Src(1, "Low", 30), Src(2, "High", 90), Src(3, "Out", 95, included: false), Src(4, "NoFindings", 80)],
            Findings = [new Finding(new SourceId(1), "low a"), new Finding(new SourceId(2), "high a"), new Finding(new SourceId(2), "high b"), new Finding(new SourceId(3), "out a")],
        };

        var (text, used) = ExecutorText.FindingsBySource(state, 10_000);

        Assert.Equal("[S2] High\n- high a\n- high b\n\n[S1] Low\n- low a", text);
        Assert.Equal([new SourceId(1), new SourceId(2)], used.OrderBy(s => s.Number));
    }

    [Fact]
    public void Findings_stop_at_the_character_limit_without_splitting_a_source()
    {
        using var h = new Harness();
        var state = h.Initial with
        {
            Sources = [Src(1, "One", 90), Src(2, "Two", 80)],
            Findings = [new Finding(new SourceId(1), "first"), new Finding(new SourceId(2), "second")],
        };

        var (text, used) = ExecutorText.FindingsBySource(state, 20);

        Assert.Equal("[S1] One\n- first", text);
        Assert.Equal([new SourceId(1)], used);
    }

    [Fact]
    public void Cut_keeps_short_text_and_never_ends_on_half_a_surrogate_pair()
    {
        Assert.Equal("abc", ExecutorText.Cut("abc", 5));
        Assert.Equal("ab", ExecutorText.Cut("abc", 2));
        Assert.Equal(string.Empty, ExecutorText.Cut("abc", 0));
        Assert.Equal("ab", ExecutorText.Cut("ab\U0001F600c", 3));
        Assert.Equal("ab\U0001F600", ExecutorText.Cut("ab\U0001F600c", 4));
    }

    [Theory]
    [InlineData("a\u202Eb", "ab")]
    [InlineData("a\u2066b\u2069c", "abc")]
    [InlineData("a\u200Eb", "ab")]
    [InlineData("a\u200Fb", "ab")]
    [InlineData("a\u061Cb", "ab")]
    public void OneLine_removes_the_bidi_characters(string text, string expected)
    {
        Assert.Equal(expected, ExecutorText.OneLine(text, 100));
    }

    [Fact]
    public void SavedReply_keeps_line_breaks_and_tabs_and_drops_other_controls_and_bidi_characters()
    {
        Assert.Equal("a\nb\tc", ExecutorText.SavedReply("a\nb\tc"));
        Assert.Equal("abcdefgh", ExecutorText.SavedReply("a\u0000b\u001Bc\rd\u202Ee\u200Ff\u061Cg\u2067h"));
    }

    [Fact]
    public void SavedReply_is_cut_at_4000_characters_with_a_marker()
    {
        var full = new string('a', ExecutorText.MaxSavedReplyCharacters);
        Assert.Equal(full, ExecutorText.SavedReply(full));

        var cut = ExecutorText.SavedReply(full + "b");

        Assert.Equal(full + " [reply cut at 4,000 characters]", cut);
        Assert.DoesNotContain("b", cut, StringComparison.Ordinal);
    }
}
