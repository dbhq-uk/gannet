using System.Net;
using System.Text;
using Gannet.Core.Services;
using Gannet.Providers.Http;

namespace Gannet.Providers.Readers;

/// <summary>
/// Fetches a page from this machine and extracts its main text. No third party sees the address. The page address comes from a search result
/// or from the model, so it is checked against <see cref="PublicAddressGuard"/> before the first request and before every redirect hop.
/// </summary>
internal sealed partial class BuiltinReader : IPageReader
{
    public const string UserAgent = "Mozilla/5.0 (compatible; gannet/1.0; +https://github.com/dbhq-uk/gannet)";

    private const int MaxBytes = 5_000_000;
    private const int MaxRedirects = 5;
    internal static readonly TimeSpan DefaultParseTimeout = HtmlExtractor.DefaultParseTimeout;
    internal static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromSeconds(30);

    internal static readonly int GateSize = HtmlExtractor.GateSize;

    private readonly HttpClient http;
    private readonly bool allowPrivateAddresses;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> resolve;
    private readonly TimeSpan downloadTimeout;
    private readonly HtmlExtractor extractor;
    private readonly TimeProvider time;

    static BuiltinReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public BuiltinReader(HttpClient http, bool allowPrivateAddresses = false)
        : this(http, allowPrivateAddresses, Dns.GetHostAddressesAsync, null)
    {
    }

    /// <summary>For tests: a fake name lookup, a parse time limit, a parse gate of another size, another parse step and a download deadline.</summary>
    internal BuiltinReader(
        HttpClient http,
        bool allowPrivateAddresses,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        TimeSpan? parseTimeout,
        SemaphoreSlim? gate = null,
        Func<Uri, string, (string Title, string Markdown)>? parse = null,
        TimeSpan? downloadTimeout = null,
        bool skipPrefilter = false,
        Func<Uri, AngleSharp.Html.Dom.IHtmlDocument, (bool Readable, string Title, string Content)>? readArticle = null,
        TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        this.http = http;
        this.allowPrivateAddresses = allowPrivateAddresses;
        this.resolve = resolve;
        this.downloadTimeout = downloadTimeout ?? DefaultDownloadTimeout;
        extractor = new HtmlExtractor(DisplayName, gate, parseTimeout, skipPrefilter, readArticle, parse, this.time);
    }

    /// <summary>For tests: the parser this reader uses.</summary>
    internal HtmlExtractor Extractor => extractor;

    public string Name => "builtin";

    public string Type => "builtin";

    public string DisplayName => "Built-in reader";

    public ServiceTerms Terms => new(true, "Fetches the page from this machine; no third party sees the address.");

    public async Task<PageContent> ReadAsync(Uri url, int maxCharacters, CancellationToken ct)
    {
        var current = url;
        for (var redirects = 0; ; redirects++)
        {
            await CheckAddressAsync(current, ct);

            // The send and the body read share one deadline, so a server that stalls cannot hold the read for ever. The parse is not under it.
            using var timer = new CancellationTokenSource(downloadTimeout, time);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5");
                request.Headers.AcceptLanguage.ParseAdd("en-GB,en;q=0.8");

                // Headers first, so the byte cap applies before HttpClient buffers a body. The response is disposed at the end of each pass.
                using var response = await ServiceHttp.SendAsync(http, request, DisplayName, deadline.Token);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (response.Headers.Location is not { } location)
                    {
                        // HttpClient could not parse the header at all: say so, rather than "no Location".
                        if (response.Headers.NonValidated.Contains("Location"))
                        {
                            throw new ServiceFailedException(DisplayName, "The site redirected to an address that is not valid.");
                        }

                        throw new ServiceFailedException(DisplayName, $"The site answered {(int)response.StatusCode} without saying where the page moved to.");
                    }

                    if (redirects >= MaxRedirects)
                    {
                        throw new ServiceFailedException(DisplayName, "The page redirected too many times.");
                    }

                    // A malformed Location (for example "http:127.0.0.1") is a typed failure, never a UriFormatException.
                    if (!Uri.TryCreate(current, location, out var next))
                    {
                        throw new ServiceFailedException(DisplayName, "The site redirected to an address that is not valid.");
                    }

                    current = next;
                    continue;
                }

                var downloaded = await DownloadAsync(response, deadline.Token);
                timer.CancelAfter(Timeout.InfiniteTimeSpan);
                return await FinishAsync(current, downloaded, maxCharacters, ct);
            }
            catch (OperationCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new ServiceFailedException(DisplayName, "The page took too long to download.");
            }
        }
    }

    private async Task CheckAddressAsync(Uri url, CancellationToken ct)
    {
        if (allowPrivateAddresses)
        {
            if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            {
                throw new ServiceFailedException(DisplayName, "Only http and https addresses can be read.");
            }

            return;
        }

        await PublicAddressGuard.EnsurePublicAsync(url, resolve, ct);
    }

    private sealed record Downloaded(string MediaType, bool IsHtml, string Body);

    /// <summary>Reads the body (capped) and maps an error status or a challenge to a typed failure. Everything here runs under the download deadline.</summary>
    private async Task<Downloaded> DownloadAsync(HttpResponseMessage response, CancellationToken token)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "text/html";
        var isHtml = mediaType is "text/html" or "application/xhtml+xml";
        var isText = isHtml || mediaType == "text/plain";

        // A challenge page can come with a success or a 5xx status, so read those bodies. Other types are not read at all.
        var body = isText && (response.IsSuccessStatusCode || (int)response.StatusCode >= 500) ? await ReadCappedAsync(response, token) : string.Empty;
        if (HtmlExtractor.LooksLikeChallenge(body))
        {
            throw new ChallengeDetectedException(DisplayName, "The site answered with a bot challenge page.");
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new PageGoneException(DisplayName, $"The page is gone ({(int)response.StatusCode}).");
        }

        await HttpErrors.EnsureSuccessAsync(response, DisplayName, website: true, token);

        if (!isText)
        {
            // The server chose this text, so it is shown only when it has an ordinary shape.
            throw new ServiceFailedException(
                DisplayName,
                OrdinaryMediaType().IsMatch(mediaType)
                    ? $"The page is {mediaType}, which the built-in reader does not read."
                    : "The page is a type the built-in reader does not read.");
        }

        return new Downloaded(mediaType, isHtml, body);
    }

    private async Task<PageContent> FinishAsync(Uri url, Downloaded page, int maxCharacters, CancellationToken ct)
    {
        if (!page.IsHtml)
        {
            return new PageContent(url, url.Host, TextCap.Cut(page.Body.Trim(), maxCharacters), Name);
        }

        var (title, markdown) = await extractor.ExtractAsync(url, page.Body, ct);
        return new PageContent(url, title, TextCap.Cut(markdown.Trim(), maxCharacters), Name);
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9.+-]{1,30}/[a-z0-9.+-]{1,60}$")]
    private static partial System.Text.RegularExpressions.Regex OrdinaryMediaType();

    /// <summary>Reads at most <see cref="MaxBytes"/>; anything after that is left unread.</summary>
    private static async Task<string> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (buffer.Length < MaxBytes)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, MaxBytes - buffer.Length)), ct);
            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
        }

        Encoding encoding;
        try
        {
            var charset = response.Content.Headers.ContentType?.CharSet;
            encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }

        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
    }
}
