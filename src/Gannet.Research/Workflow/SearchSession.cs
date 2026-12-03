using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Services;
using Gannet.Research.Workflow.Executors;

namespace Gannet.Research.Workflow;

/// <summary>A tool asked for more searches or page reads than the budget allows. <see cref="What"/> is "searches" or "pages".</summary>
public sealed class BudgetSpentException(string what) : Exception($"No {what} left in the budget.")
{
    public string What { get; } = what;
}

/// <summary>A tool named a source this run has not fetched.</summary>
public sealed class UnknownSourceException(string text) : Exception($"There is no source '{text}'.");

/// <summary>
/// The outcome of one page read. <see cref="Error"/> holds reader names and error kinds only, never text from a page
/// or a server.
/// </summary>
public sealed record PageReadResult(SourceId Source, bool Ok, string? Text, string? Reader, string? Error);

/// <summary>
/// The code that holds the evidence, for one search step. Every result is stored under a source ID the moment it is
/// fetched, so attribution never depends on the model (AGENTS.md rule 1). Page text and snippets go to
/// <see cref="RunContext"/>, never into the state or an event (rule 2).
/// One session is shared by tool calls that run in parallel. Everything that changes (the source list, the numbering,
/// the URL map, the budget counters, the reads in flight) changes under one lock, and no lock is held across an await.
/// </summary>
public sealed class SearchSession
{
    private const int MaxTitleCharacters = 300;

    private readonly RunContext run;
    private readonly Func<RunEvent, ValueTask> emit;
    private readonly int round;
    private readonly object gate = new();
    private readonly List<Source> sources;
    private readonly Dictionary<string, SourceId> byUrl = [];
    private readonly List<string> searchesRun;
    private readonly Dictionary<SourceId, Task<PageReadResult>> reading = [];
    private readonly HashSet<SourceId> freeTries = [];
    private int nextNumber;
    private int searchesThisStep;
    private int pagesRead;
    private int pagesAtStart;
    private int? pageLimitThisStep;

    public SearchSession(RunContext run, ResearchState state, Func<RunEvent, ValueTask> emit)
    {
        this.run = run;
        this.emit = emit;
        round = state.Round;
        sources = [.. state.Sources];
        foreach (var source in sources)
        {
            byUrl.TryAdd(UrlNormaliser.Key(source.Url), source.Id);
        }

        searchesRun = [.. state.SearchesRun];
        nextNumber = sources.Count == 0 ? 1 : sources.Max(s => s.Id.Number) + 1;
        pagesRead = state.PagesRead;
        pagesAtStart = state.PagesRead;
    }

    public IReadOnlyList<Source> Sources
    {
        get
        {
            lock (gate)
            {
                return [.. sources];
            }
        }
    }

    /// <summary>Searches this step may still run. The budget is per round, so a session starts it afresh.</summary>
    public int SearchesLeft
    {
        get
        {
            lock (gate)
            {
                return Math.Max(0, run.Budget.MaxSearches - searchesThisStep);
            }
        }
    }

    /// <summary>
    /// Page reads this step may still attempt: what the run has left, and, when <see cref="LimitPagesThisStep"/> was called,
    /// what is left of that limit. The budget is per run, so it carries over from the state.
    /// </summary>
    public int PagesLeft
    {
        get
        {
            lock (gate)
            {
                return PagesLeftLocked();
            }
        }
    }

    /// <summary>
    /// The pages one round may read: an even share of what the run has left over the rounds still to run, this one
    /// included. So pages a round does not use roll forward, and the last round takes the rest. At least one page while
    /// the run has any left, and never more than it has left.
    /// </summary>
    public int RoundPageShare(int round, int maxRounds)
    {
        var left = PagesLeft;
        var roundsToGo = Math.Max(1, maxRounds - round + 1);
        return Math.Min(left, Math.Max(1, left / roundsToGo));
    }

    /// <summary>Caps the pages this step may read, counted from now, so an agent cannot spend the whole run's pages in one round.</summary>
    public void LimitPagesThisStep(int pages)
    {
        lock (gate)
        {
            pagesAtStart = pagesRead;
            pageLimitThisStep = Math.Max(0, pages);
        }
    }

    private int PagesLeftLocked()
    {
        var left = Math.Max(0, run.Budget.MaxPages - pagesRead);
        return pageLimitThisStep is { } limit ? Math.Min(left, Math.Max(0, limit - (pagesRead - pagesAtStart))) : left;
    }

    /// <summary>The search snippet for a source, from memory; empty if there is none (it is not kept across a resume).</summary>
    public string SnippetOf(SourceId id) => run.TryGetSnippet(id, out var snippet) ? snippet : string.Empty;

    public async Task<IReadOnlyList<Source>> SearchAsync(string query, string? reason, CancellationToken ct)
    {
        lock (gate)
        {
            if (searchesThisStep >= run.Budget.MaxSearches)
            {
                throw new BudgetSpentException("searches");
            }

            searchesThisStep++;
            searchesRun.Add(query);
        }

        await emit(new SearchStarted(round, query, reason));
        IReadOnlyList<SearchHit> hits;
        try
        {
            hits = await run.Search.SearchAsync(query, run.Budget.ResultsPerSearch, ct);
        }
        catch (ServiceException e)
        {
            // Typed errors carry gannet's own words: they never include a response body.
            await emit(new SearchFailed(round, query, run.Search.Name, e.ErrorKind, e.Message));
            return [];
        }
        catch (HttpRequestException e) when (e.InnerException is ServiceException inner)
        {
            await emit(new SearchFailed(round, query, run.Search.Name, inner.ErrorKind, inner.Message));
            return [];
        }
        catch (HttpRequestException e)
        {
            // The wording is fixed: the exception's own message can carry server text.
            var status = e.StatusCode is { } code ? $" ({(int)code})" : string.Empty;
            await emit(new SearchFailed(round, query, run.Search.Name, "failed", $"The search service could not be reached{status}."));
            return [];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await emit(new SearchFailed(round, query, run.Search.Name, "failed", "Timed out."));
            return [];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A bug in a search service must not end the run. Only the type name is kept: the message can carry server text.
            await emit(new SearchFailed(round, query, run.Search.Name, "failed", $"The search failed unexpectedly ({e.GetType().Name})."));
            return [];
        }

        var found = new List<Source>();
        lock (gate)
        {
            foreach (var hit in hits.Where(IsFetchable).Take(run.Budget.ResultsPerSearch))
            {
                var key = UrlNormaliser.Key(hit.Url);
                if (byUrl.TryGetValue(key, out var existing))
                {
                    // The same page found again keeps its first ID, and is listed once however often a search returns it.
                    // If it was only a search result before and this search returns its page text, that counts as read.
                    var index = sources.FindIndex(s => s.Id == existing);
                    if (!sources[index].PageRead && !string.IsNullOrWhiteSpace(hit.Content))
                    {
                        run.StorePage(existing, hit.Content);
                        sources[index] = sources[index] with { PageRead = true, Reader = run.Search.Name };
                    }

                    if (found.All(f => f.Id != existing))
                    {
                        found.Add(sources[index]);
                    }

                    continue;
                }

                var id = new SourceId(nextNumber++);
                var title = ExecutorText.OneLine(hit.Title, MaxTitleCharacters);
                var source = new Source(id, hit.Url, title.Length == 0 ? hit.Url.Host : title, run.Search.Name, query, round);
                run.StoreSnippet(id, hit.Snippet ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(hit.Content))
                {
                    run.StorePage(id, hit.Content);
                    source = source with { PageRead = true, Reader = run.Search.Name };
                }

                sources.Add(source);
                byUrl[key] = id;
                found.Add(source);
            }
        }

        await emit(new SearchResults(round, query, [.. found.Select(s => new SourceRef(s.Id, s.Title, s.Url))]));
        return found;
    }

    public async Task<PageReadResult> ReadAsync(SourceId id, CancellationToken ct)
    {
        while (true)
        {
            Source source;
            Task<PageReadResult>? inFlight;
            TaskCompletionSource<PageReadResult>? mine = null;
            var charged = false;
            lock (gate)
            {
                source = sources.FirstOrDefault(s => s.Id == id) ?? throw new UnknownSourceException(id.ToString());
                if (run.TryGetPage(id, out var cached))
                {
                    return new PageReadResult(id, true, cached, source.Reader, null);
                }

                if (!reading.TryGetValue(id, out inFlight))
                {
                    // The state says this page was already paid for, but its text is not in memory (the run was resumed
                    // from a checkpoint). Reading it again once is free; the text is then cached. If that try fails, the
                    // next one is charged like any other read.
                    var free = source.PageRead && freeTries.Add(id);
                    if (!free)
                    {
                        if (PagesLeftLocked() == 0)
                        {
                            throw new BudgetSpentException("pages");
                        }

                        pagesRead++;
                        charged = true;
                    }

                    mine = new TaskCompletionSource<PageReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    reading[id] = mine.Task;
                }
            }

            if (mine is null)
            {
                // Another call is already reading this page: wait for its result instead of reading it twice. If that
                // read is cancelled and this call's own token is live, start again from the top.
                try
                {
                    return await inFlight!.WaitAsync(ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }
            }

            PageReadResult result;
            try
            {
                result = await FetchAsync(source, ct);
            }
            catch (OperationCanceledException)
            {
                // Nothing was read, so the page goes back to the budget (unless the text was kept before the cancel).
                lock (gate)
                {
                    reading.Remove(id);
                    if (!run.TryGetPage(id, out _))
                    {
                        if (charged)
                        {
                            pagesRead--;
                        }
                        else
                        {
                            freeTries.Remove(id);
                        }
                    }
                }

                mine.TrySetCanceled();
                throw;
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    reading.Remove(id);
                }

                mine.TrySetException(e);
                _ = mine.Task.Exception;    // observed here, so no waiting call is needed to keep it from being unobserved
                throw;
            }

            lock (gate)
            {
                reading.Remove(id);
            }

            mine.TrySetResult(result);
            return result;
        }
    }

    public ResearchState ApplyTo(ResearchState target)
    {
        lock (gate)
        {
            return target with { Sources = [.. sources], SearchesRun = [.. searchesRun], PagesRead = pagesRead };
        }
    }

    private static bool IsFetchable(SearchHit hit) =>
        hit.Url.IsAbsoluteUri && hit.Url.Scheme is "http" or "https";

    private async Task<PageReadResult> FetchAsync(Source source, CancellationToken ct)
    {
        var id = source.Id;
        await emit(new PageReadStarted(id, source.Url));
        var outcome = await run.Readers.ReadAsync(source.Url, run.MaxPageCharacters, ct);
        foreach (var failure in outcome.Failures)
        {
            await emit(new PageReadFailed(id, failure.Reader, failure.Error, failure.Message));
        }

        if (outcome.Page is null)
        {
            return new PageReadResult(id, false, null, null, string.Join("; ", outcome.Failures.Select(f => $"{f.Reader}: {f.Error}")));
        }

        // The text and the source's reader are set in one step, so a read that finds the text also finds the reader.
        // The store cuts the text to the page limit and returns what it kept: that is what is counted and handed on.
        string text;
        lock (gate)
        {
            text = run.StorePage(id, outcome.Page.Markdown);
            var index = sources.FindIndex(s => s.Id == id);
            sources[index] = sources[index] with { PageRead = true, Reader = outcome.Page.Reader };
        }

        await emit(new PageRead(id, outcome.Page.Reader, text.Length));
        return new PageReadResult(id, true, text, outcome.Page.Reader, null);
    }
}
