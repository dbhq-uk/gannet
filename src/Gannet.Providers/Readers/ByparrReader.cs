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
    internal const int MaxHtmlCharacters = 5_000_000;

    // One cap per Byparr address for the whole process: a reader is made per run, but every run shares the same browsers.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    private readonly string endpoint;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim gate;
    private readonly HtmlExtractor extractor;

    public ByparrReader(HttpClient http, string name, ServiceOptions options, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
        : base(http, name, options, resolve)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint)
            || !Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"Byparr needs its address: set Gannet:Readers:Services:{name}:Endpoint, such as http://byparr:8191.", nameof(options));
        }

        endpoint = options.Endpoint.TrimEnd('/') + "/v1";
        timeout = TimeSpan.FromSeconds(options.TimeoutSeconds is > 0 ? options.TimeoutSeconds.Value : DefaultTimeoutSeconds);
        var size = options.MaxConcurrent is > 0 ? options.MaxConcurrent.Value : DefaultMaxConcurrent;
        gate = Gates.GetOrAdd(endpoint, _ => new SemaphoreSlim(size, size));
        extractor = new HtmlExtractor(DisplayName);
    }

    public override string Type => "byparr";

    public override string DisplayName => "Byparr";

    public override ServiceTerms Terms => new(true,
        "Self-hosted: your own Byparr browser fetches the page, so no third party sees the address. It gets past bot checks, and some sites' terms forbid automated access: read gently.");

    /// <summary>Time Byparr gets to answer after its own page limit. Tests shorten it.</summary>
    internal TimeSpan AnswerGrace { get; init; } = TimeSpan.FromSeconds(15);

    protected override async Task<(string Title, string Markdown)> FetchAsync(Uri url, CancellationToken ct)
    {
        // Wait for a browser no longer than one page may take; past that the next reader is the better bet.
        if (!await gate.WaitAsync(timeout, ct))
        {
            throw new ServiceFailedException(DisplayName, "Byparr is busy; try the next reader.");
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

    private async Task<string> LoadAsync(Uri url, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout + AnswerGrace);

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
}
