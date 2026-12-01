using Gannet.Core.Configuration;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Gannet.Research.Runs;
using Gannet.TestSupport;
using Microsoft.Extensions.Options;

namespace Gannet.Research.Tests.Runs;

public class RequestBuilderTests
{
    private static RequestBuilder Builder(Action<GannetOptions>? configure = null)
    {
        var options = new GannetOptions();
        configure?.Invoke(options);
        var catalog = new FakeServiceCatalog(new FakeSearchProvider("fake", _ => []), new FakePageReader("builtin", u => new PageContent(u, "", "", "builtin")));
        return new RequestBuilder(Options.Create(options), catalog, new FakeChatClientFactory(new ScriptedChatClient((_, _) => ScriptedChatClient.Text("")), new ModelCapabilities(32768, true)));
    }

    [Fact]
    public void Defaults_fill_what_the_caller_left_out()
    {
        // Readers default through EffectiveReaders (Task 11 review), so no setup is needed here.
        var request = Builder(_ => { }).Build(new ResearchInput { Question = "  How do gannets dive?  " }, "owner@example.com");

        Assert.Equal("How do gannets dive?", request.Question);
        Assert.Equal("owner@example.com", request.Owner);
        Assert.Equal("scripted", request.MainModel);
        Assert.Null(request.FastModel);
        Assert.Equal("fake", request.Search);
        Assert.Equal(["builtin"], request.Readers);
        Assert.Equal("apa", request.CitationStyle);
        Assert.Equal(1, request.Budget.MaxRounds);
    }

    [Fact]
    public void Overrides_out_of_range_are_refused_with_the_range()
    {
        var rounds = Assert.Throws<ArgumentException>(() => Builder().Build(new ResearchInput { Question = "Why?", Rounds = 9 }, "local"));
        Assert.Contains("Rounds must be 0 to 3.", rounds.Message, StringComparison.Ordinal);
        var pages = Assert.Throws<ArgumentException>(() => Builder().Build(new ResearchInput { Question = "Why?", MaxPages = 500 }, "local"));
        Assert.Contains("MaxPages must be 0 to 40.", pages.Message, StringComparison.Ordinal);
        Assert.Equal(3, Builder().Build(new ResearchInput { Question = "Why?", Rounds = 3 }, "local").Budget.MaxRounds);
    }

    [Theory]
    [InlineData("", "3 to 2,000 characters")]
    [InlineData("hi", "3 to 2,000 characters")]
    public void Questions_must_be_a_sensible_length(string question, string message)
    {
        var error = Assert.Throws<ArgumentException>(() => Builder().Build(new ResearchInput { Question = question }, "local"));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_question_over_the_limit_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Builder().Build(new ResearchInput { Question = new string('a', 2001) }, "local"));
        Assert.Equal(2000, Builder().Build(new ResearchInput { Question = new string('a', 2000) }, "local").Question.Length);
    }

    [Fact]
    public void Unknown_names_are_rejected_before_a_run_starts()
    {
        Assert.Throws<UnknownServiceException>(() => Builder().Build(new ResearchInput { Question = "Why?", Model = "gpt-9" }, "local"));
        Assert.Throws<UnknownServiceException>(() => Builder().Build(new ResearchInput { Question = "Why?", Search = "bing" }, "local"));
        Assert.Throws<UnknownServiceException>(() => Builder().Build(new ResearchInput { Question = "Why?", Readers = ["nope"] }, "local"));
        Assert.Throws<ArgumentException>(() => Builder().Build(new ResearchInput { Question = "Why?", CitationStyle = "harvard" }, "local"));
    }
}
