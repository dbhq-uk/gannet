using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Research.Workflow.Executors;

namespace Gannet.Research.Workflow;

/// <summary>
/// The search agent's two tools. Plain code over a <see cref="SearchSession"/>; every answer is a sentence the model can
/// act on, and no failure is thrown at the model except cancellation.
/// What the model sees may hold search snippets and page text. What is saved never does: those answers go to the chat
/// through <see cref="ChatLog"/>'s twin methods, with a redacted copy in gannet's own words (AGENTS.md rule 2).
/// <c>read_page</c> takes a source ID and nothing else, so a page that tries to steer the agent to an address cannot get
/// that address fetched: only a URL the session itself got from a search is ever read.
/// </summary>
public sealed class SearchTools(SearchSession session, ChatLog? chat = null, int concurrency = 4) : IDisposable
{
    public const int PagePreviewCharacters = 1500;
    internal const int MaxQueryCharacters = 200;
    internal const int MaxReasonCharacters = 300;
    internal const int MaxModelTextInAnswerCharacters = 40;
    private const int SnippetCharacters = 200;
    private const string NoCallsLeft = "No tool calls left. Finish with a short summary of what you found.";

    // Tool calls in one model response can run at once; this keeps them to the run's model concurrency.
    private readonly SemaphoreSlim limit = new(Math.Max(1, concurrency));

    // A model can put any number of calls in one response. Past twice the search and page budget, every call gets the same
    // short answer, so neither the saved chat nor the next model call grows with the model's output.
    private readonly int maxCalls = 2 * (session.SearchesLeft + session.PagesLeft);
    private int calls;
    private int queued;

    // Pages whose start was shown to the model in this step. A claim is made before the read and given back if it fails.
    private readonly ConcurrentDictionary<SourceId, byte> shown = new();

    /// <summary>Calls waiting for a free slot under the concurrency limit.</summary>
    internal int Queued => Volatile.Read(ref queued);

    public void Dispose() => limit.Dispose();

    [Description("Search the web. Returns the sources found, each with an ID like S3, its title, its address and a short snippet.")]
    public async Task<string> SearchAsync(
        [Description("The search query, as a person would type it")] string query,
        [Description("One sentence on why you are running this search")] string reason,
        CancellationToken cancellationToken)
    {
        if (await OverCallLimitAsync() is { } over)
        {
            return over;
        }

        var cleanQuery = ExecutorText.OneLine(query, MaxQueryCharacters);
        var cleanReason = ExecutorText.OneLine(reason, MaxReasonCharacters);
        if (chat is not null)
        {
            await chat.ToolCallAsync($"search(\"{cleanQuery}\", \"{cleanReason}\")");
        }

        await EnterAsync(cancellationToken);
        try
        {
            return await SearchCoreAsync(cleanQuery, cleanReason, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Only the type name goes back: the message can carry server text.
            return await OwnWordsAsync($"The search tool failed ({e.GetType().Name}).");
        }
        finally
        {
            limit.Release();
        }
    }

    [Description("Read a source's page. Give its ID, like S3. Returns how the page starts; the whole page is kept for the report.")]
    public async Task<string> ReadPageAsync(
        [Description("The source ID, like S3")] string sourceId,
        CancellationToken cancellationToken)
    {
        if (await OverCallLimitAsync() is { } over)
        {
            return over;
        }

        var text = ExecutorText.OneLine(sourceId, MaxModelTextInAnswerCharacters);
        if (text.Length == 0)
        {
            text = "(none)";
        }

        if (chat is not null)
        {
            await chat.ToolCallAsync($"read_page({text})");
        }

        await EnterAsync(cancellationToken);
        try
        {
            return await ReadCoreAsync(sourceId, text, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await OwnWordsAsync($"The read_page tool failed ({e.GetType().Name}).");
        }
        finally
        {
            limit.Release();
        }
    }

    private async Task<string> SearchCoreAsync(string query, string reason, CancellationToken cancellationToken)
    {
        if (query.Length == 0)
        {
            return await OwnWordsAsync("The search needs a query. Give the words to search for.");
        }

        IReadOnlyList<Source> found;
        try
        {
            found = await session.SearchAsync(query, reason.Length == 0 ? null : reason, cancellationToken);
        }
        catch (BudgetSpentException)
        {
            return await OwnWordsAsync("No searches left in this round. Read the most promising pages, then finish with a short summary of what you found.");
        }

        if (found.Count == 0)
        {
            return await OwnWordsAsync("No results, or the search service failed. Try different words.");
        }

        var full = new StringBuilder();
        foreach (var source in found)
        {
            var snippet = ExecutorText.OneLine(session.SnippetOf(source.Id), SnippetCharacters + 1);
            full.Append(CultureInfo.InvariantCulture, $"{source.Id} | {source.Title} | {source.Url} | {(snippet.Length > SnippetCharacters ? snippet[..SnippetCharacters] + "..." : snippet)}\n");
        }

        full.Append(CultureInfo.InvariantCulture, $"({session.SearchesLeft} searches and {session.PagesLeft} page reads left.)");
        var answer = full.ToString();
        if (chat is not null)
        {
            var redacted = string.Create(CultureInfo.InvariantCulture, $"{found.Count} results: {string.Join("; ", found.Select(s => $"{s.Id} {s.Title}"))}");
            await chat.ToolResultWithResultTextAsync(answer, redacted);
        }

        return answer;
    }

    private async Task<string> ReadCoreAsync(string sourceId, string text, CancellationToken cancellationToken)
    {
        var unknown = $"There is no source {text}. Use an ID from a search result, like S3.";
        if (!SourceId.TryParse(sourceId?.Trim(), out var id))
        {
            return await OwnWordsAsync(unknown);
        }

        if (!shown.TryAdd(id, 0))
        {
            return await OwnWordsAsync($"{id} was read above. Its start is in that result.");
        }

        var kept = false;
        try
        {
            PageReadResult result;
            try
            {
                result = await session.ReadAsync(id, cancellationToken);
            }
            catch (UnknownSourceException)
            {
                return await OwnWordsAsync(unknown);
            }
            catch (BudgetSpentException)
            {
                return await OwnWordsAsync("No page reads left. Finish with a short summary of what you found.");
            }

            if (!result.Ok || result.Text is null)
            {
                return await OwnWordsAsync($"Could not read {id} ({result.Error}). Try another source.");
            }

            var preview = result.Text.Length > PagePreviewCharacters ? result.Text[..PagePreviewCharacters] : result.Text;
            var answer = string.Create(CultureInfo.InvariantCulture, $"{preview}\n[{result.Text.Length:N0} characters kept for the report. {session.PagesLeft} page reads left.]");
            if (chat is not null)
            {
                var reader = string.IsNullOrEmpty(result.Reader) ? string.Empty : $" with {result.Reader}";
                await chat.ToolResultWithResultTextAsync(answer, string.Create(CultureInfo.InvariantCulture, $"{id} read{reader} ({result.Text.Length:N0} characters); page text not kept"));
            }

            kept = true;
            return answer;
        }
        finally
        {
            if (!kept)
            {
                shown.TryRemove(id, out _);
            }
        }
    }

    /// <summary>Null while calls remain. Past the limit, the same sentence for every call, logged once.</summary>
    private async Task<string?> OverCallLimitAsync()
    {
        var n = Interlocked.Increment(ref calls);
        if (n <= maxCalls)
        {
            return null;
        }

        if (n == maxCalls + 1)
        {
            await OwnWordsAsync(NoCallsLeft);
        }

        return NoCallsLeft;
    }

    private async Task EnterAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit.Wait(0))
        {
            return;
        }

        Interlocked.Increment(ref queued);
        try
        {
            await limit.WaitAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref queued);
        }
    }

    /// <summary>An answer made only of gannet's own words: safe to save as it is.</summary>
    private async Task<string> OwnWordsAsync(string text)
    {
        if (chat is not null)
        {
            await chat.ToolResultAsync(text);
        }

        return text;
    }
}
