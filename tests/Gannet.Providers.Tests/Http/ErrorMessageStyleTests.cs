using System.Net;
using System.Net.Sockets;
using Gannet.Core.Services;
using Gannet.Providers.Http;
using Gannet.Providers.Readers;
using Gannet.TestSupport;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;

namespace Gannet.Providers.Tests.Http;

/// <summary>One rule for what gannet says when a call fails: sentence case and a full stop, in gannet's own words.</summary>
public class ErrorMessageStyleTests
{
    private sealed class ThrowingHandler(Exception error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw error;
    }

    private static Task<IPAddress[]> PublicDns(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });

    private static async Task<ServiceException> Failure(Func<Task> action) => await Assert.ThrowsAnyAsync<ServiceException>(action);

    private static async Task Send(Exception error)
    {
        using var http = new HttpClient(new ThrowingHandler(error));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example/x");
        await ServiceHttp.SendAsync(http, request, "Tavily", CancellationToken.None);
    }

    private static Task Read(StubHttpHandler handler, string url = "https://birds.example/gannets") =>
        new BuiltinReader(handler.Client(), false, PublicDns, TimeSpan.FromMinutes(10), new SemaphoreSlim(1)).ReadAsync(new Uri(url), 8000, CancellationToken.None);

    private static HttpResponseMessage Body(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    public static TheoryData<string> Cases =>
    [
        "timeout",
        "circuit-open",
        "rate-limiter",
        "body-too-large",
        "not-json",
        "scheme",
        "login-in-address",
        "private-address",
        "unresolved-host",
        "private-name",
        "unreachable-name",
        "too-much-markup",
        "too-deeply-nested",
        "unreadable-type",
        "redirect-without-location",
        "bot-challenge-page",
    ];

    private static Task Trigger(string name) => name switch
    {
        "timeout" => Send(new TimeoutRejectedException("timeout")),
        "circuit-open" => Send(new BrokenCircuitException("open")),
        "rate-limiter" => Send(new RateLimiterRejectedException(TimeSpan.FromSeconds(1))),
        "body-too-large" => JsonRead.ParseAsync(Body("{\"a\":\"" + new string('x', 200) + "\"}"), "Brave", 100, CancellationToken.None),
        "not-json" => JsonRead.ParseAsync(Body("<html>nope</html>"), "Brave", CancellationToken.None),
        "scheme" => PublicAddressGuard.EnsurePublicAsync(new Uri("ftp://site.example/a"), PublicDns, CancellationToken.None),
        "login-in-address" => PublicAddressGuard.EnsurePublicAsync(new Uri("https://user:pw@site.example/a"), PublicDns, CancellationToken.None),
        "private-address" => PublicAddressGuard.EnsurePublicAsync(new Uri("http://192.168.1.20/a"), PublicDns, CancellationToken.None),
        "unresolved-host" => PublicAddressGuard.EnsurePublicAsync(new Uri("https://site.example/a"), (_, _) => throw new SocketException(), CancellationToken.None),
        "private-name" => PublicAddressGuard.EnsurePublicAsync(new Uri("https://rebind.example/a"), (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.168.1.20") }), CancellationToken.None),
        "unreachable-name" => Task.FromException(PublicAddressGuard.Unreachable("site.example")),
        "too-much-markup" => Read(new StubHttpHandler(_ => StubHttpHandler.Text("<html><body>" + string.Concat(Enumerable.Repeat("<p>x</p>", 400_000))))),
        "too-deeply-nested" => Read(new StubHttpHandler(_ => StubHttpHandler.Text("<html><body>" + string.Concat(Enumerable.Repeat("<div>", 20_000))))),
        "unreadable-type" => Read(new StubHttpHandler(_ => StubHttpHandler.Text("%PDF", "application/pdf"))),
        "redirect-without-location" => Read(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found))),
        "bot-challenge-page" => Read(new StubHttpHandler(_ =>
        {
            var response = StubHttpHandler.Text("<html></html>");
            response.Headers.Add("cf-mitigated", "challenge");
            return response;
        })),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_failure_message_starts_with_a_capital_and_ends_with_a_full_stop(string name)
    {
        var error = await Failure(() => Trigger(name));

        Assert.True(char.IsUpper(error.Message[0]), error.Message);
        Assert.EndsWith(".", error.Message, StringComparison.Ordinal);
    }
}
