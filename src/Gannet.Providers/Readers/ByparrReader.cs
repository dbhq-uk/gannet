using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Gannet.Core.Configuration;
using Gannet.Core.Services;
using Gannet.Providers.Http;

namespace Gannet.Providers.Readers;

/// <summary>
/// Reads a page through a self-hosted Byparr (or FlareSolverr) browser service: <c>POST {Endpoint}/v1</c> with <c>request.get</c>. The browser gets through
/// "checking your browser" pages the built-in reader cannot. The HTML it returns goes through the same <see cref="HtmlExtractor"/> as the built-in reader.
/// The address is checked before it is sent (<see cref="RemoteReaderBase"/>), but the browser follows redirects and runs page script itself, so keep
/// Byparr on a network that cannot reach private addresses (deploy/docker/egress-firewall.sh). Spec s.5, 30 Nov 2026.
/// </summary>
internal sealed class ByparrReader : RemoteReaderBase
{
    internal const int DefaultTimeoutSeconds = 60;
    internal const int DefaultMaxConcurrent = 2;
    internal const int MaxTimeoutSeconds = 600;
    internal const int MaxHtmlCharacters = 5_000_000;

    // One cap per Byparr address for the whole process: a reader is made per run, but every run shares the same browsers.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    private readonly string endpoint;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim gate;
    private readonly HtmlExtractor extractor;
    private readonly TimeProvider time;

    public ByparrReader(HttpClient http, string name, ServiceOptions options, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, TimeProvider? time = null)
        : base(http, name, options, resolve)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint)
            || !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"Byparr needs its address: set Gannet:Readers:Services:{name}:Endpoint, such as http://byparr:8191.", nameof(options));
        }

        endpoint = options.Endpoint.TrimEnd('/') + "/v1";
        this.time = time ?? TimeProvider.System;
        if (options.TimeoutSeconds is { } seconds and not (>= 1 and <= MaxTimeoutSeconds))
        {
            throw new ArgumentException($"Gannet:Readers:Services:{name}:TimeoutSeconds must be from 1 to {MaxTimeoutSeconds}.", nameof(options));
        }

        timeout = TimeSpan.FromSeconds(options.TimeoutSeconds ?? DefaultTimeoutSeconds);
        var size = options.MaxConcurrent is > 0 ? options.MaxConcurrent.Value : DefaultMaxConcurrent;

        // The first reader made for an address fixes the cap for that address; a later MaxConcurrent for the same address is ignored.
        gate = Gates.GetOrAdd(endpoint, _ => new SemaphoreSlim(size, size));
        extractor = new HtmlExtractor(DisplayName);
    }

    /// <summary>For tests: the parser this reader uses.</summary>
    internal HtmlExtractor Extractor => extractor;

    public override string Type => "byparr";

    public override string DisplayName => "Byparr";

    public override ServiceTerms Terms => new(true,
        "Self-hosted: your own Byparr browser fetches the page, so no third party sees the address. It gets past bot checks, and some sites' terms forbid automated access: read gently.");

    /// <summary>Time Byparr gets to answer after its own page limit. Tests shorten it.</summary>
    internal TimeSpan AnswerGrace { get; init; } = TimeSpan.FromSeconds(15);

    protected override async Task<(string Title, string Markdown)> FetchAsync(Uri url, CancellationToken ct)
    {
        // Wait for a browser no longer than one page may take; past that the next reader is the better bet.
        using (var wait = Limit(timeout, ct))
        {
            try
            {
                await gate.WaitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ServiceFailedException(DisplayName, "Byparr is busy; try the next reader.");
            }
        }

        string html;
        try
        {
            html = await LoadAsync(url, ct);
        }
        finally
        {
            gate.Release();
        }

        return await extractor.ExtractAsync(url, html, ct);
    }

    // A token that is cancelled by the caller or when the limit passes on this reader's clock.
    private Limited Limit(TimeSpan limit, CancellationToken ct) => new(limit, time, ct);

    private async Task<string> LoadAsync(Uri url, CancellationToken ct)
    {
        using var deadline = Limit(timeout + AnswerGrace, ct);

        // Not ServiceHttp.SendCheckedAsync: Byparr answers its own errors with a 500 and a JSON body, and its 401 or 403 would not mean a missing key.
        using var request = PostJson(endpoint, new { cmd = "request.get", url = url.ToString(), maxTimeout = (int)timeout.TotalMilliseconds });
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ServiceFailedException(DisplayName, "Byparr took too long to load the page.");
        }
        catch (HttpRequestException e)
        {
            throw new ServiceFailedException(DisplayName, $"Byparr could not be reached ({e.HttpRequestError}).");
        }

        using (response)
        {
            JsonDocument json;
            try
            {
                json = await JsonRead.ParseAsync(response, DisplayName, deadline.Token, BodyDeadline);
            }
            catch (ServiceException) when (!response.IsSuccessStatusCode)
            {
                throw new ServiceFailedException(DisplayName, $"Byparr answered {(int)response.StatusCode}.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ServiceFailedException(DisplayName, "Byparr took too long to load the page.");
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                // The connection dropped after the headers; the exception's own text is not passed on.
                throw new ServiceFailedException(DisplayName, "Byparr could not be reached (the connection dropped).");
            }

            using (json)
            {
                return Interpret(json.RootElement);
            }
        }
    }

    /// <summary>Maps Byparr's answer to the page's HTML or a typed failure. The page's status needs gannet's own Byparr build (deploy/docker/byparr).</summary>
    internal static string Interpret(JsonElement root)
    {
        const string Name = "Byparr";
        if (!string.Equals(root.Str("status"), "ok", StringComparison.OrdinalIgnoreCase))
        {
            // Byparr's message can quote the page or the browser's error, so it is never passed on.
            throw new ServiceFailedException(Name, "Byparr could not load the page.");
        }

        var solution = root.Prop("solution");
        var status = solution.Prop("status") is { ValueKind: JsonValueKind.Number } s && s.TryGetInt32(out var code) ? code : 200;
        switch (status)
        {
            case 404 or 410:
                throw new PageGoneException(Name, $"The page is gone ({status}).");
            case 401 or 403:
                throw new ChallengeDetectedException(Name, $"The site refused Byparr's browser ({status}).");
            case 429:
                throw new RateLimitedException(Name, null, "The site is limiting the request rate (429).");
            case >= 400:
                throw new ServiceFailedException(Name, $"The page answered {status} to Byparr.");
        }

        var contentType = solution.Str("contentType");
        if (contentType.Length > 0 && !IsHtmlOrText(contentType))
        {
            throw new ServiceFailedException(Name, "Byparr returned a file, which gannet does not read.");
        }

        var html = solution.Str("response");
        if (HtmlExtractor.LooksLikeChallenge(html))
        {
            throw new ChallengeDetectedException(Name, "Byparr's browser did not get past the site's challenge.");
        }

        return html.Length > MaxHtmlCharacters ? html[..MaxHtmlCharacters] : html;
    }

    private static bool IsHtmlOrText(string contentType) =>
        contentType.Split(';')[0].Trim().ToLowerInvariant() is "text/html" or "application/xhtml+xml" or "text/plain";

    private sealed class Limited : IDisposable
    {
        private readonly CancellationTokenSource limit;
        private readonly CancellationTokenSource linked;

        public Limited(TimeSpan after, TimeProvider time, CancellationToken ct)
        {
            limit = new CancellationTokenSource(after, time);
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        }

        public CancellationToken Token => linked.Token;

        public void Dispose()
        {
            linked.Dispose();
            limit.Dispose();
        }
    }
}
