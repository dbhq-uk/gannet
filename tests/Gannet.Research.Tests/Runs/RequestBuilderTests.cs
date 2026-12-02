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

    private static RequestBuilder TwoReaderBuilder()
    {
        var jina = new FakePageReader("jina", u => new PageContent(u, "", "", "jina"));
        var builtin = new FakePageReader("builtin", u => new PageContent(u, "", "", "builtin"));
        var catalog = new TwoReaderCatalog(new FakeSearchProvider("fake", _ => []), jina, builtin);
        return new RequestBuilder(Options.Create(new GannetOptions()), catalog, new FakeChatClientFactory(new ScriptedChatClient((_, _) => ScriptedChatClient.Text("")), new ModelCapabilities(32768, true)));
    }

    [Fact]
    public void A_list_longer_than_the_configured_readers_is_refused()
    {
        var names = Enumerable.Range(0, 100).Select(i => $"r{i}").ToList();
        var error = Assert.Throws<ArgumentException>(() => TwoReaderBuilder().Build(new ResearchInput { Question = "Why?", Readers = names }, "local"));
        Assert.Contains("at most 2 readers", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("jina", "jina")]
    [InlineData("jina", "JINA")]
    public void A_reader_named_twice_is_refused_whatever_its_case(string first, string second)
    {
        var error = Assert.Throws<ArgumentException>(() => TwoReaderBuilder().Build(new ResearchInput { Question = "Why?", Readers = [first, second] }, "local"));
        Assert.Contains("Name each reader once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_configured_readers_in_any_order_still_work()
    {
        Assert.Equal(["builtin", "jina"], TwoReaderBuilder().Build(new ResearchInput { Question = "Why?", Readers = ["builtin", "jina"] }, "local").Readers);
        Assert.Equal(["jina"], TwoReaderBuilder().Build(new ResearchInput { Question = "Why?", Readers = ["jina"] }, "local").Readers);
    }

    private sealed class TwoReaderCatalog(ISearchProvider search, params IPageReader[] readers) : IServiceCatalog
    {
        public IReadOnlyList<ServiceDescriptor> SearchServices => [new(search.Name, search.Type, search.DisplayName, search.Terms, search.ReturnsPageContent)];

        public IReadOnlyList<ServiceDescriptor> Readers => readers.Select(r => new ServiceDescriptor(r.Name, r.Type, r.DisplayName, r.Terms, true)).ToList();

        public IReadOnlyList<ModelDescriptor> Models => [new("scripted", "Fake", "scripted")];

        public ISearchProvider GetSearch(string name) => name == search.Name ? search : throw new UnknownServiceException("search service", name, [search.Name]);

        public IPageReader GetReader(string name) =>
            readers.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) ?? throw new UnknownServiceException("reader", name, readers.Select(r => r.Name).ToList());

        public Task<ServiceCheckResult> CheckAsync(string kind, string name, CancellationToken ct) => Task.FromResult(new ServiceCheckResult(true, "ok"));
    }
}
