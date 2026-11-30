using System.Text.Json;
using Gannet.Core.Json;
using Gannet.Core.Storage;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace Gannet.Research.Workflow;

/// <summary>Agent Framework checkpoints in gannet's blob storage: local disk, or any S3-compatible store.</summary>
public sealed class BlobCheckpointStore(IBlobStore blobs) : JsonCheckpointStore
{
    private sealed record IndexEntry(string Id, string? Parent);

    private readonly SemaphoreSlim gate = new(1, 1);

    public static CheckpointManager CreateManager(IBlobStore blobs) =>
        CheckpointManager.CreateJson(new BlobCheckpointStore(blobs), GannetJson.CreateOptions());

    public override async ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
    {
        var info = new CheckpointInfo(sessionId, Guid.NewGuid().ToString("N"));
        await blobs.PutAsync(Key(sessionId, info.CheckpointId), JsonSerializer.SerializeToUtf8Bytes(value), CancellationToken.None);

        await gate.WaitAsync();
        try
        {
            var index = await ReadIndexAsync(sessionId);
            index.Add(new IndexEntry(info.CheckpointId, parent?.CheckpointId));
            await blobs.PutAsync(IndexKey(sessionId), JsonSerializer.SerializeToUtf8Bytes(index, GannetJson.Options), CancellationToken.None);
        }
        finally
        {
            gate.Release();
        }

        return info;
    }

    public override async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        var bytes = await blobs.GetAsync(Key(sessionId, key.CheckpointId), CancellationToken.None)
            ?? throw new KeyNotFoundException($"No checkpoint {key.CheckpointId} for run {sessionId}.");
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    public override async ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null)
    {
        var index = await ReadIndexAsync(sessionId);
        return index
            .Where(e => withParent is null || e.Parent == withParent.CheckpointId)
            .Select(e => new CheckpointInfo(sessionId, e.Id))
            .ToList();
    }

    private async Task<List<IndexEntry>> ReadIndexAsync(string sessionId)
    {
        var bytes = await blobs.GetAsync(IndexKey(sessionId), CancellationToken.None);
        return bytes is null ? [] : JsonSerializer.Deserialize<List<IndexEntry>>(bytes, GannetJson.Options) ?? [];
    }

    private static string Key(string sessionId, string checkpointId) => $"checkpoints/{sessionId}/{checkpointId}.json";

    private static string IndexKey(string sessionId) => $"checkpoints/{sessionId}/index.json";
}
