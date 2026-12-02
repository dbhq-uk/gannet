using AngleSharp.Html.Dom;
using Gannet.Core.Services;
using ReverseMarkdown;

namespace Gannet.Providers.Readers;

/// <summary>
/// Turns fetched HTML into a title and Markdown, with the limits that keep a hostile page from hurting the process: a fast pre-filter, a process-wide cap
/// on parse workers, a parse thread with a large stack, and a time limit. Moved out of <see cref="BuiltinReader"/> on 30 Nov 2026 so that the Byparr reader
/// parses a page exactly as the built-in reader does. Failures carry the display name of the reader that fetched the page.
/// </summary>
internal sealed class HtmlExtractor
{
    internal static readonly TimeSpan DefaultParseTimeout = TimeSpan.FromSeconds(60);

    // A process-wide cap on parse workers, shared by every reader that parses HTML. A parse that times out is abandoned, not stopped, so it keeps its
    // slot until it really ends.
    internal static readonly int GateSize = Math.Max(1, Environment.ProcessorCount / 2);
    internal static readonly SemaphoreSlim SharedGate = new(GateSize, GateSize);

    // The parser recurses, and a stack overflow cannot be caught, so the parse runs on its own thread with a stack larger than the default.
    private const int ParseStackBytes = 16 * 1024 * 1024;

    private readonly string displayName;
    private readonly SemaphoreSlim gate;
    private readonly TimeSpan parseTimeout;
    private readonly TimeProvider time;
    private readonly bool skipPrefilter;
    private readonly Func<Uri, IHtmlDocument, (bool Readable, string Title, string Content)> readArticle;
    private readonly Func<Uri, string, (string Title, string Markdown)> parse;

    public HtmlExtractor(
        string displayName,
        SemaphoreSlim? gate = null,
        TimeSpan? parseTimeout = null,
        bool skipPrefilter = false,
        Func<Uri, IHtmlDocument, (bool Readable, string Title, string Content)>? readArticle = null,
        Func<Uri, string, (string Title, string Markdown)>? parse = null,
        TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        this.displayName = displayName;
        this.gate = gate ?? SharedGate;
        this.parseTimeout = parseTimeout ?? DefaultParseTimeout;
        this.skipPrefilter = skipPrefilter;
        this.readArticle = readArticle ?? ReadArticleWithSmartReader;
        this.parse = parse ?? Extract;
    }

    /// <summary>For tests: the gate that caps parse workers.</summary>
    internal SemaphoreSlim Gate => gate;

    internal static bool LooksLikeChallenge(string body) =>
        body.Contains("<title>Just a moment...</title>", StringComparison.OrdinalIgnoreCase)
        || body.Contains("Attention Required! | Cloudflare", StringComparison.OrdinalIgnoreCase)
        || body.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase);

    public async Task<(string Title, string Markdown)> ExtractAsync(Uri url, string html, CancellationToken ct)
    {
        // A fast pre-filter: it refuses the obvious hostile shapes in milliseconds. It is not the guard. The exact limits are in PageParser.
        var scan = skipPrefilter ? HtmlScan.Ok : HtmlDepth.Scan(html);
        switch (scan)
        {
            case HtmlScan.TooDeep:
                throw new ServiceFailedException(displayName, "The page is too deeply nested to read.");
            case HtmlScan.TooManyElements:
                throw new ServiceFailedException(displayName, "The page has too many elements to read.");
        }

        // Wait for a slot, for as long as a parse may take. Cancellation here is a cancellation, not a "busy".
        using (var limit = new CancellationTokenSource(parseTimeout, time))
        using (var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct))
        {
            try
            {
                await gate.WaitAsync(either.Token);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new ServiceFailedException(displayName, "The reader is busy; try the next reader.");
            }
        }

        // Parsing cannot be cancelled. The slot is released when the worker really ends, not when the caller gives up: on a timeout the worker
        // thread is abandoned, not stopped, so it keeps its slot and at most GateSize threads can be busy at once.
        var done = new TaskCompletionSource<(string Title, string Markdown)>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var worker = new Thread(() => RunParse(url, html, done), ParseStackBytes) { IsBackground = true, Name = "gannet-parse" };
            worker.Start();
        }
        catch
        {
            gate.Release();
            throw;
        }

        try
        {
            return await done.Task.WaitAsync(parseTimeout, time, ct);
        }
        catch (TimeoutException)
        {
            throw new ServiceFailedException(displayName, "The page took too long to parse.");
        }
    }

    private void RunParse(Uri url, string html, TaskCompletionSource<(string Title, string Markdown)> done)
    {
        (string Title, string Markdown) result = default;
        Exception? failure = null;
        try
        {
            result = parse(url, html);
        }
        catch (Exception e) when (e is OperationCanceledException or ServiceFailedException)
        {
            // Our own typed refusals (too many elements, too deep) and cancellation pass through as they are.
            failure = e;
        }
        catch (Exception)
        {
            // A parser can throw on a hostile page. Its message can quote page text, so it is never passed on.
            failure = new ServiceFailedException(displayName, "The page could not be parsed.");
        }
        finally
        {
            gate.Release();
        }

        if (failure is null)
        {
            done.SetResult(result);
        }
        else
        {
            done.SetException(failure);
        }
    }

    private (string Title, string Markdown) Extract(Uri url, string html)
    {
        // Parsed once, here, with the limits applied by the parser (PageParser). SmartReader gets the parsed document and never parses hostile HTML itself.
        var document = PageParser.Parse(html, displayName);

        // Read the fallback text first: SmartReader rewrites the tree it is given.
        var (text, pageTitle) = PageParser.PlainText(document);

        var (readable, articleTitle, content) = readArticle(url, document);

        // A second line of defence: an article far longer than the page it came from means the serialiser multiplied something (cloned elements, say). ReverseMarkdown
        // is not run on it.
        if (content.Length > (2L * html.Length) + 100_000)
        {
            throw new ServiceFailedException(displayName, "The page could not be parsed.");
        }

        if (readable && !string.IsNullOrWhiteSpace(content))
        {
            var markdown = new Converter(new Config
            {
                GithubFlavored = true,
                Tags = { Unknown = Config.UnknownTagsOption.Bypass },
                Formatting = { RemoveComments = true },
                Links = { SmartHref = true },
            }).Convert(content);
            return (string.IsNullOrWhiteSpace(articleTitle) ? url.Host : articleTitle.Trim(), markdown);
        }

        return (string.IsNullOrWhiteSpace(pageTitle) ? url.Host : pageTitle.Trim(), text);
    }

    private static (bool Readable, string Title, string Content) ReadArticleWithSmartReader(Uri url, IHtmlDocument document)
    {
        // Not Reader.ParseArticle(uri, string): its second argument is a User-Agent, and it downloads the address itself, past the address guard and the proxy.
        // The Reader(uri, document) constructor works on the tree we parsed and makes no request.
        var article = new SmartReader.Reader(url.ToString(), document).GetArticle();
        return (article.IsReadable, article.Title ?? string.Empty, article.Content ?? string.Empty);
    }
}
