using System.Net;
using System.Text.Json;
using Gannet.Core.Configuration;
using Gannet.Core.Services;
using Gannet.Providers.Readers;
using Gannet.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Gannet.Providers.Tests.Readers;

public class ByparrReaderTests
{
    private static readonly Uri Page = new("https://birds.example/gannets");

    private const string Article =
        "<html><head><title>How gannets dive</title></head><body><article><h1>How gannets dive</h1>" +
        "<p>Northern gannets dive from up to 30 metres and hit the water at about 85 km/h. Air sacs in the face and chest cushion the impact.</p>" +
        "<p>They fold their wings back just before entry, which turns the bird into a spear, and the nostrils open inside the bill.</p>" +
        "</article></body></html>";

    private static Task<IPAddress[]> PublicDns(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });

    // Each test gets its own Byparr address, because the browser cap is per address for the whole process.
    private static string Endpoint() => $"http://byparr-{Guid.NewGuid():N}:8191";

    private static ServiceOptions Options(string? endpoint = null, int? max = null, int? timeout = null) =>
        new() { Endpoint = endpoint ?? Endpoint(), MaxConcurrent = max, TimeoutSeconds = timeout };

    private static ByparrReader Create(HttpMessageHandler handler, ServiceOptions? options = null, TimeProvider? time = null) =>
        new(new HttpClient(handler, disposeHandler: false), "byparr", options ?? Options(), PublicDns, time);

    private static string Ok(int status = 200, string html = Article, string? contentType = null)
    {
        var solution = new Dictionary<string, object?>
        {
            ["url"] = Page.ToString(),
            ["status"] = status,
            ["response"] = html,
            ["cookies"] = Array.Empty<object>(),
            ["userAgent"] = "Mozilla/5.0",
        };
        if (contentType is not null)
        {
            solution["contentType"] = contentType;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["status"] = "ok", ["message"] = "", ["solution"] = solution });
    }

    private sealed class HeldHandler(string body) : HttpMessageHandler
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return StubHttpHandler.Json(body);
        }
    }

    [Fact]
    public async Task Reads_a_page_through_the_shared_html_extractor()
    {
        var options = Options();
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok()));

        var page = await Create(handler, options).ReadAsync(Page, 8000, CancellationToken.None);

        Assert.Equal("byparr", page.Reader);
        Assert.Contains("Air sacs in the face and chest", page.Markdown);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri(options.Endpoint + "/v1"), request.Uri);
        var body = JsonDocument.Parse(request.Body!).RootElement;
        Assert.Equal("request.get", body.GetProperty("cmd").GetString());
        Assert.Equal(Page.ToString(), body.GetProperty("url").GetString());
        Assert.Equal(60000, body.GetProperty("maxTimeout").GetInt32());
        Assert.False(body.TryGetProperty("session", out _));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    public async Task A_missing_page_is_gone(int status)
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok(status, "<html><body>Not found</body></html>")));
        var error = await Assert.ThrowsAsync<PageGoneException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.Equal($"The page is gone ({status}).", error.Message);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_refusal_is_a_challenge(int status)
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok(status, "<html><body>Denied</body></html>")));
        await Assert.ThrowsAsync<ChallengeDetectedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
    }

    [Fact]
    public async Task A_challenge_still_on_the_page_is_a_challenge()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok(200, "<html><head><title>Just a moment...</title></head><body></body></html>")));
        await Assert.ThrowsAsync<ChallengeDetectedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
    }

    [Fact]
    public async Task Too_many_requests_is_rate_limited()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok(429, "<html><body>Slow down</body></html>")));
        await Assert.ThrowsAsync<RateLimitedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
    }

    [Fact]
    public async Task A_file_is_refused_without_reading_it()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok(200, "JVBERi0xLjQK", "application/pdf")));
        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.DoesNotContain("JVBER", error.Message);
    }

    [Fact]
    public async Task Byparrs_own_error_is_a_failure_and_its_message_is_never_passed_on()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{ "status": "error", "message": "SECRET-PAGE-TEXT from the browser" }""", HttpStatusCode.InternalServerError));
        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.DoesNotContain("SECRET", error.Message);
    }

    [Fact]
    public async Task An_answer_that_is_not_json_is_a_failure_with_its_status()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Text("<html>SECRET bad gateway</html>", status: HttpStatusCode.BadGateway));
        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.Equal("Byparr answered 502.", error.Message);
    }

    [Fact]
    public async Task Byparr_down_is_a_failure_so_the_next_reader_tries()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"));
        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.StartsWith("Byparr could not be reached", error.Message);
    }

    [Fact]
    public async Task A_private_address_is_refused_before_byparr_is_called()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Ok()));
        var reader = new ByparrReader(handler.Client(), "byparr", Options(), (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.1") }));

        await Assert.ThrowsAnyAsync<ServiceException>(() => reader.ReadAsync(new Uri("http://router.example/"), 8000, CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_page_waits_for_a_free_browser_and_gives_up_after_the_timeout()
    {
        var clock = new FakeTimeProvider();
        var handler = new HeldHandler(Ok());
        var endpoint = Endpoint();
        var first = Create(handler, Options(endpoint, max: 1, timeout: 10), clock).ReadAsync(Page, 8000, CancellationToken.None);
        await handler.Started.Task;

        // A reader made later for the same address, with another MaxConcurrent, still shares the first reader's cap of one.
        var second = Create(handler, Options(endpoint, max: 5, timeout: 10), clock).ReadAsync(Page, 8000, CancellationToken.None);
        Assert.False(second.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(10));

        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => second);
        Assert.Equal("Byparr is busy; try the next reader.", error.Message);

        handler.Release.SetResult();
        Assert.Contains("Air sacs", (await first).Markdown);
    }

    [Fact]
    public async Task A_slot_is_free_again_after_a_failure()
    {
        var failing = new StubHttpHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"));
        var options = Options(max: 1, timeout: 10);
        await Assert.ThrowsAsync<ServiceFailedException>(() => Create(failing, options).ReadAsync(Page, 8000, CancellationToken.None));

        var working = new StubHttpHandler(_ => StubHttpHandler.Json(Ok()));
        Assert.Contains("Air sacs", (await Create(working, options).ReadAsync(Page, 8000, CancellationToken.None)).Markdown);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_a_browser_is_a_cancellation()
    {
        var clock = new FakeTimeProvider();
        var handler = new HeldHandler(Ok());
        var options = Options(max: 1, timeout: 30);
        var first = Create(handler, options, clock).ReadAsync(Page, 8000, CancellationToken.None);
        await handler.Started.Task;

        using var cts = new CancellationTokenSource();
        var second = Create(handler, options, clock).ReadAsync(Page, 8000, cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        handler.Release.SetResult();
        await first;
    }

    [Fact]
    public async Task A_page_that_takes_too_long_is_a_failure()
    {
        var clock = new FakeTimeProvider();
        var handler = new HeldHandler(Ok());
        var reader = Create(handler, Options(timeout: 1), clock);

        var read = reader.ReadAsync(Page, 8000, CancellationToken.None);
        await handler.Started.Task;
        clock.Advance(TimeSpan.FromSeconds(16));

        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => read);
        Assert.Equal("Byparr took too long to load the page.", error.Message);
    }

    [Fact]
    public async Task Byparr_gets_a_grace_period_after_its_own_page_limit()
    {
        var clock = new FakeTimeProvider();
        var handler = new HeldHandler(Ok());
        var reader = new ByparrReader(new HttpClient(handler), "byparr", Options(timeout: 10), PublicDns, clock) { AnswerGrace = TimeSpan.FromSeconds(5) };

        var read = reader.ReadAsync(Page, 8000, CancellationToken.None);
        await handler.Started.Task;

        // At the page limit Byparr has not answered, but it still has its grace: the read is waiting, and a late answer is used.
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(read.IsCompleted);
        handler.Release.SetResult();
        Assert.Contains("Air sacs", (await read).Markdown);
    }

    [Fact]
    public async Task No_answer_after_the_grace_is_a_failure()
    {
        var clock = new FakeTimeProvider();
        var handler = new HeldHandler(Ok());
        var reader = new ByparrReader(new HttpClient(handler), "byparr", Options(timeout: 10), PublicDns, clock) { AnswerGrace = TimeSpan.FromSeconds(5) };

        var read = reader.ReadAsync(Page, 8000, CancellationToken.None);
        await handler.Started.Task;
        clock.Advance(TimeSpan.FromSeconds(14));
        Assert.False(read.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => read);
        Assert.Equal("Byparr took too long to load the page.", error.Message);
    }

    [Fact]
    public async Task A_connection_that_drops_mid_body_is_a_failure_in_gannets_words()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new DroppingStream()) });
        var error = await Assert.ThrowsAsync<ServiceFailedException>(() => Create(handler).ReadAsync(Page, 8000, CancellationToken.None));
        Assert.DoesNotContain("SECRET", error.Message);
        Assert.StartsWith("Byparr could not be reached", error.Message);
    }

    private sealed class DroppingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("SECRET connection reset");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("SECRET connection reset");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(601)]
    [InlineData(int.MaxValue)]
    public void A_timeout_outside_the_range_is_refused(int seconds)
    {
        var error = Assert.Throws<ArgumentException>(() => new ByparrReader(new HttpClient(), "byparr", Options(timeout: seconds), PublicDns));
        Assert.Contains("TimeoutSeconds", error.Message);
    }

    [Fact]
    public void A_huge_page_is_cut_before_it_is_parsed()
    {
        using var json = JsonDocument.Parse(Ok(200, "<html><body><p>" + new string('a', 6_000_000) + "</p></body></html>"));
        Assert.Equal(5_000_000, ByparrReader.Interpret(json.RootElement).Length);
    }

    [Fact]
    public void An_endpoint_is_required()
    {
        var error = Assert.Throws<ArgumentException>(() => new ByparrReader(new HttpClient(), "byparr", new ServiceOptions(), PublicDns));
        Assert.Contains("Gannet:Readers:Services:byparr:Endpoint", error.Message);
    }
}
