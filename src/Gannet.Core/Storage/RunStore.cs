using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Core.Services;
using Microsoft.Extensions.Logging;

namespace Gannet.Core.Storage;

/// <summary>
/// Saves runs, their event logs and an index of summaries in a blob store. The index lock is per instance,
/// so register this as a singleton: two instances over one store can lose index updates.
/// </summary>
public sealed partial class RunStore(IBlobStore blobs, TimeProvider time, ILogger<RunStore>? log = null) : IRunStore
{
    // Run IDs whose run.json the last scan could not index (damaged, unreadable, or an ID that differs by case).
    // The lost-run check ignores them, so one bad file does not turn every load into a rebuild.
    private readonly ConcurrentDictionary<string, byte> unindexable = new(StringComparer.Ordinal);
    private const string IndexKey = "runs/index.json";
    private readonly SemaphoreSlim indexLock = new(1, 1);
    private static readonly TimeSpan LostRunCheckInterval = TimeSpan.FromSeconds(30);
    // Monotonic timestamp of the last lost-run check, long.MinValue for never. The fast path reads it outside the lock,
    // so it is published with Volatile; wall time is not used because a clock set backwards would stall the check.
    private long lastLostRunCheck = long.MinValue;

    public TimeProvider Time { get; } = time;

    public async Task SaveAsync(RunRecord run, CancellationToken ct)
    {
        if (!RunIds.IsValid(run.Id))
        {
            throw new ArgumentException($"Invalid run ID '{run.Id}'.", nameof(run));
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(run, GannetJson.Options);

        // The record and its index entry change under one lock, so two saves of one run cannot leave them disagreeing.
        await UpdateIndexAsync(
            async index =>
            {
                await blobs.PutAsync(RunKey(run.Id), bytes, ct);
                return index.Where(s => !SameId(s.Id, run.Id)).Append(RunSummary.From(run));
            },
            ct);
    }

    public async Task<RunRecord?> GetAsync(string id, CancellationToken ct)
    {
        if (!RunIds.IsValid(id))
        {
            return null;
        }

        var bytes = await blobs.GetAsync(RunKey(id), ct);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RunRecord>(bytes, GannetJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<RunSummary>> ListAsync(string? owner, CancellationToken ct)
    {
        var index = await ReadIndexAsync(ct);
        return [.. index.Where(s => owner is null || SameOwner(s.Owner, owner)).OrderByDescending(s => s.CreatedAt)];
    }

    public async Task SaveEventsAsync(string id, IReadOnlyList<RunEvent> events, CancellationToken ct)
    {
        if (!RunIds.IsValid(id))
        {
            throw new ArgumentException($"Invalid run ID '{id}'.", nameof(id));
        }

        var text = new StringBuilder();
        foreach (var e in events.Where(e => e is not ITransientEvent))
        {
            text.Append(JsonSerializer.Serialize(e, GannetJson.Options)).Append('\n');
        }

        await blobs.PutAsync(EventsKey(id), Encoding.UTF8.GetBytes(text.ToString()), ct);
    }

    public async Task<IReadOnlyList<RunEvent>> GetEventsAsync(string id, CancellationToken ct)
    {
        if (!RunIds.IsValid(id))
        {
            return [];
        }

        var bytes = await blobs.GetAsync(EventsKey(id), ct);
        if (bytes is null)
        {
            return [];
        }

        var events = new List<RunEvent>();
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // An event from another version, or a last line cut short by a crash, is skipped rather than fatal.
            try
            {
                if (JsonSerializer.Deserialize<RunEvent>(line, GannetJson.Options) is { } e)
                {
                    events.Add(e);
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
            }
        }

        return events;
    }

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        if (!RunIds.IsValid(id))
        {
            return;
        }

        await UpdateIndexAsync(
            async index =>
            {
                foreach (var key in (await blobs.ListAsync($"runs/{id}/", ct)).Concat(await blobs.ListAsync($"checkpoints/{id}/", ct)))
                {
                    await blobs.DeleteAsync(key, ct);
                }

                return index.Where(s => !SameId(s.Id, id));
            },
            ct);
    }

    public async Task<RunSummary?> FindPreviousAsync(string owner, string question, CancellationToken ct)
    {
        var normalised = QuestionNormaliser.Normalise(question);
        var index = await ReadIndexAsync(ct);
        return index
            .Where(s => SameOwner(s.Owner, owner) && s.Status == RunStatus.Completed && QuestionNormaliser.Normalise(s.Question) == normalised)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefault();
    }

    private static string RunKey(string id) => $"runs/{id}/run.json";

    private static string EventsKey(string id) => $"runs/{id}/events.jsonl";

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

    private static bool SameOwner(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Rebuilds the index from the run records under runs/. Records that cannot be read are skipped.</summary>
    public async Task RebuildIndexAsync(CancellationToken ct)
    {
        await indexLock.WaitAsync(ct);
        try
        {
            await WriteIndexAsync(await ScanRunsAsync(ct), ct);
            Volatile.Write(ref lastLostRunCheck, Time.GetTimestamp()); // this rebuild has just looked at every run file
        }
        finally
        {
            indexLock.Release();
        }
    }

    private async Task<List<RunSummary>> ReadIndexAsync(CancellationToken ct)
    {
        if (await TryReadIndexAsync(ct) is { } index)
        {
            if (!LostRunCheckDue())
            {
                return index;
            }

            // The check lists the whole runs/ folder, so it runs at most once per interval and one caller at a time.
            await indexLock.WaitAsync(ct);
            try
            {
                if (!LostRunCheckDue())
                {
                    // Another caller checked (and rebuilt if it had to) while this one waited: read what it left.
                    return await TryReadIndexAsync(ct) ?? await RebuildLockedAsync(ct);
                }

                // Re-read inside the lock, as the missing-index path does, so a rebuild never works from a stale copy.
                index = await TryReadIndexAsync(ct) ?? await RebuildLockedAsync(ct);
                if (await LostARunAsync(index, ct))
                {
                    // Another process saved a run this index never saw. The run files are the truth: rebuild.
                    index = await RebuildLockedAsync(ct);
                }

                Volatile.Write(ref lastLostRunCheck, Time.GetTimestamp());
                return index;
            }
            finally
            {
                indexLock.Release();
            }
        }

        // The index is missing or damaged: rebuild it once, under the lock, and read what the rebuild wrote.
        await indexLock.WaitAsync(ct);
        try
        {
            if (await TryReadIndexAsync(ct) is { } read)
            {
                return read;
            }

            var rebuilt = await RebuildLockedAsync(ct);
            Volatile.Write(ref lastLostRunCheck, Time.GetTimestamp()); // this rebuild has just looked at every run file
            return rebuilt;
        }
        finally
        {
            indexLock.Release();
        }
    }

    private bool LostRunCheckDue() =>
        Volatile.Read(ref lastLostRunCheck) is var last && (last == long.MinValue || Time.GetElapsedTime(last) >= LostRunCheckInterval);

    /// <summary>Null when the stored index is missing or cannot be parsed. Call with the lock held to act on that.</summary>
    private async Task<List<RunSummary>?> TryReadIndexAsync(CancellationToken ct)
    {
        var bytes = await blobs.GetAsync(IndexKey, ct);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<RunSummary>>(bytes, GannetJson.Options)?.Where(s => s is not null).ToList() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>True when a run file exists whose ID the index lacks. Only lists keys; it reads no run files.</summary>
    private async Task<bool> LostARunAsync(List<RunSummary> index, CancellationToken ct)
    {
        var known = index.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var key in await blobs.ListAsync("runs/", ct))
        {
            var parts = key.Split('/');
            if (parts.Length == 3 && parts[2] == "run.json" && RunIds.IsValid(parts[1]) && !known.Contains(parts[1]) && !unindexable.ContainsKey(parts[1]))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<List<RunSummary>> RebuildLockedAsync(CancellationToken ct)
    {
        var rebuilt = await ScanRunsAsync(ct);
        await WriteIndexAsync(rebuilt, ct);
        return rebuilt;
    }

    private async Task<List<RunSummary>> ScanRunsAsync(CancellationToken ct)
    {
        var summaries = new List<RunSummary>();
        foreach (var key in await blobs.ListAsync("runs/", ct))
        {
            var parts = key.Split('/');
            if (parts.Length != 3 || parts[2] != "run.json" || !RunIds.IsValid(parts[1]))
            {
                continue;
            }

            try
            {
                if (await blobs.GetAsync(key, ct) is not { } bytes)
                {
                    continue;
                }

                if (JsonSerializer.Deserialize<RunRecord>(bytes, GannetJson.Options) is { } run && SameId(run.Id, parts[1]))
                {
                    summaries.Add(RunSummary.From(run));
                    unindexable.TryRemove(parts[1], out _);
                }
                else
                {
                    NoteUnindexable(parts[1]);
                }
            }
            catch (BlobTooLargeException)
            {
                // One record over the size cap must not fail every list.
                NoteUnindexable(parts[1]);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                // An unreadable record is left out of the index rather than failing the rebuild.
                NoteUnindexable(parts[1]);
            }
        }

        return summaries;
    }

    private void NoteUnindexable(string id)
    {
        if (unindexable.TryAdd(id, 0) && log is not null)
        {
            LogUnindexable(log, id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The saved record for run {RunId} could not be read, so it is left out of the run list")]
    private static partial void LogUnindexable(ILogger logger, string runId);

    private Task WriteIndexAsync(List<RunSummary> index, CancellationToken ct) =>
        blobs.PutAsync(IndexKey, JsonSerializer.SerializeToUtf8Bytes(index, GannetJson.Options), ct);

    private async Task UpdateIndexAsync(Func<List<RunSummary>, Task<IEnumerable<RunSummary>>> change, CancellationToken ct)
    {
        await indexLock.WaitAsync(ct);
        try
        {
            var current = await TryReadIndexAsync(ct) ?? await RebuildLockedAsync(ct);
            await WriteIndexAsync((await change(current)).ToList(), ct);
        }
        finally
        {
            indexLock.Release();
        }
    }
}
