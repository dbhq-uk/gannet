using System.Net;
using System.Text.Json;
using Gannet.Core;
using Gannet.Core.Configuration;
using Gannet.Core.Services;
using Gannet.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Gannet.Providers.Tests;

public class ServiceCatalogTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGannetCore(configuration);
        services.AddGannetProviders(configuration);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static IServiceCatalog Build(Dictionary<string, string?> settings) => BuildProvider(settings).GetRequiredService<IServiceCatalog>();

    [Fact]
    public void Zero_config_offers_keyless_tavily_builtin_and_jina()
    {
        var catalog = Build([]);
        Assert.Equal(["tavily"], catalog.SearchServices.Select(s => s.Name));
        Assert.Equal(["builtin", "jina"], catalog.Readers.Select(r => r.Name));
        Assert.Equal("tavily", catalog.GetSearch("tavily").Type);
    }

    [Fact]
    public void Configured_entries_use_their_type_or_their_name()
    {
        var catalog = Build(new()
        {
            ["Gannet:Search:brave-work:Type"] = "brave",
            ["Gannet:Search:brave-work:ApiKey"] = "k",
            ["Gannet:Search:searxng:Endpoint"] = "http://localhost:8888",
            ["Gannet:Readers:Services:brightdata:Type"] = "brightdata-unlocker",
            ["Gannet:Readers:Services:brightdata:ApiKey"] = "bd",
            ["Gannet:Readers:Services:brightdata:Zone"] = "z",
        });

        Assert.Equal(["brave-work", "searxng"], catalog.SearchServices.Select(s => s.Name).Order());
        Assert.Equal("brave", catalog.GetSearch("brave-work").Type);
        Assert.Equal("brightdata-unlocker", catalog.GetReader("brightdata").Type);
        Assert.Contains("builtin", catalog.Readers.Select(r => r.Name));
    }

    [Fact]
    public void Unknown_names_list_what_is_configured()
    {
        var catalog = Build([]);
        var error = Assert.Throws<UnknownServiceException>(() => catalog.GetSearch("bing"));
        Assert.Contains("tavily", error.Message, StringComparison.Ordinal);
        Assert.Throws<UnknownServiceException>(() => catalog.GetReader("nope"));
    }

    [Fact]
    public void Unknown_type_fails_at_start_with_the_valid_types()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Build(new() { ["Gannet:Search:x:Type"] = "bing" }));
        Assert.Contains("tavily", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Descriptors_never_carry_keys()
    {
        var catalog = Build(new() { ["Gannet:Search:serper:ApiKey"] = "super-secret" });
        Assert.DoesNotContain("super-secret", JsonSerializer.Serialize(catalog.SearchServices), StringComparison.Ordinal);
    }

    [Fact]
    public void Budget_binds_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Gannet:Budget:MaxRounds"] = "0" }).Build();
        var services = new ServiceCollection().AddGannetCore(configuration).BuildServiceProvider();
        Assert.Equal(0, services.GetRequiredService<IOptions<GannetOptions>>().Value.Budget.MaxRounds);
    }

    [Fact]
    public void Every_search_type_and_reader_type_can_be_built()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Gannet:Search:searxng:Endpoint"] = "http://localhost:8888",
            ["Gannet:Search:parallel:ApiKey"] = "k",
            ["Gannet:Readers:Services:brightdata-unlocker:ApiKey"] = "k",
            ["Gannet:Readers:Services:brightdata-unlocker:Zone"] = "z",
            ["Gannet:Readers:Services:parallel-extract:ApiKey"] = "k",
        };
        foreach (var type in new[] { "tavily", "brave", "serper", "firecrawl", "exa", "duckduckgo" })
        {
            settings[$"Gannet:Search:{type}:ApiKey"] = "k";
        }

        settings["Gannet:Search:brightdata:ApiKey"] = "k";
        settings["Gannet:Search:brightdata:Zone"] = "z";
        foreach (var type in new[] { "jina", "firecrawl", "tavily-extract", "exa-contents" })
        {
            settings[$"Gannet:Readers:Services:{type}:ApiKey"] = "k";
        }

        var catalog = Build(settings);

        Assert.Equal(9, catalog.SearchServices.Count);
        Assert.Equal(7, catalog.Readers.Count);
        Assert.Equal(
            ["brave", "brightdata", "duckduckgo", "exa", "firecrawl", "parallel", "searxng", "serper", "tavily"],
            catalog.SearchServices.Select(s => s.Type).Order());
        Assert.Equal(
            ["brightdata-unlocker", "builtin", "exa-contents", "firecrawl", "jina", "parallel-extract", "tavily-extract"],
            catalog.Readers.Select(r => r.Type).Order());
    }

    [Fact]
    public void Byparr_is_a_reader_and_needs_its_address()
    {
        var catalog = Build(new() { ["Gannet:Readers:Services:byparr:Endpoint"] = "http://byparr:8191" });
        Assert.Contains("byparr", catalog.Readers.Select(r => r.Name));
        Assert.Equal("byparr", catalog.GetReader("byparr").Type);

        Assert.ThrowsAny<ArgumentException>(() => Build(new() { ["Gannet:Readers:Services:byparr:MaxConcurrent"] = "1" }));
    }

    [Fact]
    public void The_builtin_reader_gets_the_private_address_option()
    {
        var allowed = Build(new() { ["Gannet:Readers:AllowPrivateAddresses"] = "true" });
        var refused = Build([]);

        Assert.True(PrivateAddressesAllowed(allowed.GetReader("builtin")));
        Assert.False(PrivateAddressesAllowed(refused.GetReader("builtin")));
    }

    private static bool PrivateAddressesAllowed(IPageReader reader) =>
        (bool)typeof(Gannet.Providers.Readers.BuiltinReader).GetField("allowPrivateAddresses", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(reader)!;

    [Fact]
    public void A_remote_reader_missing_its_zone_fails_at_start_without_printing_the_key()
    {
        var error = Assert.Throws<ArgumentException>(() => Build(new()
        {
            ["Gannet:Readers:Services:brightdata:Type"] = "brightdata-unlocker",
            ["Gannet:Readers:Services:brightdata:ApiKey"] = "bd-secret-key",
        }));
        Assert.Contains("Zone", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bd-secret-key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void S3_kind_resolves_an_S3_blob_store_without_touching_the_network()
    {
        using var provider = BuildProvider(new()
        {
            ["Gannet:Storage:Kind"] = "S3",
            ["Gannet:Storage:S3:ServiceUrl"] = "https://account.r2.cloudflarestorage.com",
            ["Gannet:Storage:S3:Bucket"] = "gannet",
            ["Gannet:Storage:S3:AccessKeyId"] = "dummy-id",
            ["Gannet:Storage:S3:SecretAccessKey"] = "dummy-secret",
        });
        Assert.IsType<Gannet.Providers.Storage.S3BlobStore>(provider.GetRequiredService<Gannet.Core.Storage.IBlobStore>());
    }

    [Fact]
    public void S3_kind_with_no_settings_fails_naming_the_first_missing_one()
    {
        using var provider = BuildProvider(new() { ["Gannet:Storage:Kind"] = "S3" });
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Gannet.Core.Storage.IBlobStore>());
        Assert.Contains("Gannet:Storage:S3:ServiceUrl", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Local_kind_keeps_the_local_blob_store()
    {
        using var provider = BuildProvider(new() { ["Gannet:Storage:Path"] = Path.Combine(Path.GetTempPath(), "gannet-catalog-test") });
        Assert.IsType<Gannet.Core.Storage.LocalDiskBlobStore>(provider.GetRequiredService<Gannet.Core.Storage.IBlobStore>());
    }

    [Theory]
    [InlineData("http://proxy-user:SECRET-PROXY-PASSWORD@proxy.example:8080")]
    [InlineData("http://proxy-user@proxy.example:8080")]
    public void A_proxy_url_with_a_user_name_or_password_is_refused_at_start_up_without_echoing_it(string url)
    {
        using var provider = BuildProvider(new() { ["Gannet:Readers:Proxy:Url"] = url });

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IServiceCatalog>());

        Assert.Contains("Gannet:Readers:Proxy:Username", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("proxy-user", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("proxy.example", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_proxy_url_that_is_not_an_absolute_address_is_refused_without_echoing_it()
    {
        using var provider = BuildProvider(new() { ["Gannet:Readers:Proxy:Url"] = "SECRET-not a url" });

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IServiceCatalog>());

        Assert.DoesNotContain("SECRET", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_proxy_url_with_separate_credentials_is_accepted()
    {
        using var provider = BuildProvider(new()
        {
            ["Gannet:Readers:Proxy:Url"] = "http://proxy.example:8080",
            ["Gannet:Readers:Proxy:Username"] = "u",
            ["Gannet:Readers:Proxy:Password"] = "p",
        });

        Assert.NotNull(provider.GetRequiredService<IServiceCatalog>());
    }

    [Fact]
    public async Task The_duckduckgo_request_carries_exactly_one_user_agent()
    {
        var stub = new StubHttpHandler(_ => StubHttpHandler.Text("<html><body></body></html>"));
        using var provider = BuildProvider(
            new() { ["Gannet:Search:duckduckgo:ApiKey"] = "unused" },
            s => s.AddHttpClient(HttpClientNames.Search("duckduckgo")).ConfigurePrimaryHttpMessageHandler(() => stub));

        await provider.GetRequiredService<IServiceCatalog>().GetSearch("duckduckgo").SearchAsync("q", 3, CancellationToken.None);

        var request = Assert.Single(stub.Requests);
        Assert.Equal("gannet/1.0 (+https://github.com/dbhq-uk/gannet)", request.Headers["User-Agent"]);
    }

    [Fact]
    public async Task Other_search_clients_send_the_gannet_user_agent()
    {
        var stub = new StubHttpHandler(_ => StubHttpHandler.Json("{\"results\":[]}"));
        using var provider = BuildProvider(
            new() { ["Gannet:Search:tavily:ApiKey"] = "k" },
            s => s.AddHttpClient(HttpClientNames.Search("tavily")).ConfigurePrimaryHttpMessageHandler(() => stub));

        await provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None);

        Assert.Contains("gannet/1.0", Assert.Single(stub.Requests).Headers["User-Agent"], StringComparison.Ordinal);
    }

    private static Action<IServiceCollection> Stub(string client, HttpMessageHandler handler, bool fastRetries = true) => services =>
    {
        services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => handler);
        if (fastRetries && client.StartsWith("gannet-search-", StringComparison.Ordinal))
        {
            services.Configure<HttpStandardResilienceOptions>($"{client}-standard", o =>
            {
                o.Retry.Delay = TimeSpan.FromMilliseconds(1);
                o.Retry.BackoffType = Polly.DelayBackoffType.Constant;
                o.Retry.UseJitter = false;
            });
        }
    };

    private sealed class CountingHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int count;

        public int Count => count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, Interlocked.Increment(ref count), cancellationToken);
    }

    [Fact]
    public async Task A_paid_post_that_times_out_is_not_sent_twice()
    {
        var handler = new CountingHandler(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });
        using var provider = BuildProvider(
            new() { ["Gannet:Search:tavily:ApiKey"] = "k" },
            s =>
            {
                Stub("gannet-search-tavily", handler)(s);
                s.Configure<HttpStandardResilienceOptions>("gannet-search-tavily-standard", o => o.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(200));
            });

        await Assert.ThrowsAsync<ServiceFailedException>(() => provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None));

        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task A_paid_post_that_fails_to_connect_is_not_sent_twice()
    {
        var handler = new CountingHandler((_, _, _) => throw new HttpRequestException("connection reset"));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        await Assert.ThrowsAnyAsync<Exception>(() => provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None));

        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    public async Task A_post_is_retried_after_429_with_a_short_retry_after_and_after_5xx(HttpStatusCode status, bool withRetryAfter)
    {
        var handler = new CountingHandler((_, n, _) => Task.FromResult(n < 3
            ? WithRetryAfter(new HttpResponseMessage(status), withRetryAfter ? "0" : null)
            : StubHttpHandler.Json("{\"results\":[]}")));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        await provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None);

        Assert.Equal(3, handler.Count);
    }

    private static HttpResponseMessage WithRetryAfter(HttpResponseMessage response, string? seconds)
    {
        if (seconds is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", seconds);
        }

        return response;
    }

    [Fact]
    public async Task A_429_with_a_long_retry_after_maps_at_once_after_one_request()
    {
        var handler = new CountingHandler((_, _, _) => Task.FromResult(WithRetryAfter(
            StubHttpHandler.Json("{\"error\":{\"code\":\"QUOTA_LIMITED\"}}", HttpStatusCode.TooManyRequests), "3600")));
        using var provider = BuildProvider(new() { ["Gannet:Search:brave:ApiKey"] = "k" }, Stub("gannet-search-brave", handler));

        await Assert.ThrowsAsync<QuotaExhaustedException>(() => provider.GetRequiredService<IServiceCatalog>().GetSearch("brave").SearchAsync("q", 3, CancellationToken.None));

        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task A_429_with_a_long_retry_after_and_no_quota_code_is_a_rate_limit_with_the_wait()
    {
        var handler = new CountingHandler((_, _, _) => Task.FromResult(WithRetryAfter(new HttpResponseMessage(HttpStatusCode.TooManyRequests), "3600")));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        var error = await Assert.ThrowsAsync<RateLimitedException>(() => provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None));

        Assert.Equal(TimeSpan.FromHours(1), error.RetryAfter);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task A_429_with_no_retry_after_is_sent_once()
    {
        var handler = new CountingHandler((_, _, _) => Task.FromResult(StubHttpHandler.Json("{\"error\":{\"code\":\"QUOTA_LIMITED\"}}", HttpStatusCode.TooManyRequests)));
        using var provider = BuildProvider(new() { ["Gannet:Search:brave:ApiKey"] = "k" }, Stub("gannet-search-brave", handler));

        await Assert.ThrowsAsync<QuotaExhaustedException>(() => provider.GetRequiredService<IServiceCatalog>().GetSearch("brave").SearchAsync("q", 3, CancellationToken.None));

        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task A_429_with_a_retry_after_of_one_second_is_retried_once()
    {
        var handler = new CountingHandler((_, n, _) => Task.FromResult(n == 1
            ? WithRetryAfter(new HttpResponseMessage(HttpStatusCode.TooManyRequests), "1")
            : StubHttpHandler.Json("{\"results\":[]}")));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        await provider.GetRequiredService<IServiceCatalog>().GetSearch("tavily").SearchAsync("q", 3, CancellationToken.None);

        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task A_get_is_retried_after_a_connection_failure_on_the_service_client()
    {
        var handler = new CountingHandler((_, n, _) => n == 1
            ? throw new HttpRequestException("connection reset")
            : Task.FromResult(StubHttpHandler.Json("{\"data\":{\"title\":\"T\",\"content\":\"Page text for the reader\"}}")));
        using var provider = BuildProvider(
            new() { ["Gannet:Readers:Services:jina:ApiKey"] = "k" },
            Stub(HttpClientNames.Service, handler));
        var jina = provider.GetRequiredService<IServiceCatalog>().GetReader("jina");

        var page = await jina.ReadAsync(new Uri("https://93.184.216.34/a"), 500, CancellationToken.None);

        Assert.Equal(2, handler.Count);
        Assert.Contains("Page text", page.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_to_a_remote_reader_that_fails_to_connect_is_not_sent_twice()
    {
        var handler = new CountingHandler((_, _, _) => throw new HttpRequestException("connection reset"));
        using var provider = BuildProvider(
            new() { ["Gannet:Readers:Services:firecrawl:ApiKey"] = "k" },
            Stub(HttpClientNames.Service, handler));
        var reader = provider.GetRequiredService<IServiceCatalog>().GetReader("firecrawl");

        await Assert.ThrowsAnyAsync<Exception>(() => reader.ReadAsync(new Uri("https://93.184.216.34/a"), 500, CancellationToken.None));

        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Check_reports_an_unexpected_exception_by_type_name_only()
    {
        var handler = new CountingHandler((_, _, _) => throw new InvalidOperationException("SECRET-SERVER-TEXT"));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        var result = await provider.GetRequiredService<IServiceCatalog>().CheckAsync("search", "tavily", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains(nameof(InvalidOperationException), result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_reports_a_timeout_that_is_not_the_callers_as_a_failed_check()
    {
        var handler = new CountingHandler((_, _, _) => throw new TaskCanceledException("timed out"));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        var result = await provider.GetRequiredService<IServiceCatalog>().CheckAsync("search", "tavily", CancellationToken.None);

        Assert.Equal(new ServiceCheckResult(false, "Timed out."), result);
    }

    [Fact]
    public async Task Check_does_not_swallow_the_callers_cancellation()
    {
        var handler = new CountingHandler((_, _, ct) => throw new OperationCanceledException(ct));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetRequiredService<IServiceCatalog>().CheckAsync("search", "tavily", cts.Token));
    }

    [Fact]
    public async Task Check_still_rejects_an_unknown_kind_as_a_programming_error()
    {
        using var provider = BuildProvider([]);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.GetRequiredService<IServiceCatalog>().CheckAsync("nope", "x", CancellationToken.None));
    }

    [Fact]
    public async Task Check_reports_an_sdk_argument_exception_as_a_failed_check()
    {
        var handler = new CountingHandler((_, _, _) => throw new ArgumentException("SECRET-SDK-TEXT"));
        using var provider = BuildProvider(new() { ["Gannet:Search:tavily:ApiKey"] = "k" }, Stub("gannet-search-tavily", handler));

        var result = await provider.GetRequiredService<IServiceCatalog>().CheckAsync("search", "tavily", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains(nameof(ArgumentException), result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_still_throws_for_an_unknown_service()
    {
        using var provider = BuildProvider([]);
        await Assert.ThrowsAsync<UnknownServiceException>(() => provider.GetRequiredService<IServiceCatalog>().CheckAsync("search", "nope", CancellationToken.None));
    }

    [Theory]
    [InlineData("gannet-ollama")]
    [InlineData("gannet-anthropic")]
    [InlineData("gannet-model-chat")]
    [InlineData("gannet-model-server")]
    public void Model_clients_recycle_pooled_connections_every_five_minutes(string clientName)
    {
        using var provider = BuildProvider([]);
        var options = provider.GetRequiredService<IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>>().Get(clientName);
        var builder = new TestHandlerBuilder(provider);
        foreach (var action in options.HttpMessageHandlerBuilderActions)
        {
            action(builder);
        }

        var handler = Assert.IsType<System.Net.Http.SocketsHttpHandler>(builder.PrimaryHandler);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
    }

    private sealed class TestHandlerBuilder(IServiceProvider services) : Microsoft.Extensions.Http.HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }

        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services { get; } = services;

        public override HttpMessageHandler Build() => PrimaryHandler;
    }
}
