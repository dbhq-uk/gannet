using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gannet.Core.Domain;
using Gannet.Core.Json;
using Gannet.Core.Storage;
using Microsoft.Extensions.Logging;

namespace Gannet.Research.Workflow;

/// <summary>
/// The finished pieces of the extract and write steps, saved as each one ends. A checkpoint is taken only between
/// steps, so a run stopped inside one of them would otherwise do all of its work again. The pieces live under the run's
/// checkpoint folder, so they are deleted with its checkpoints. Only the model's own words are kept here (findings and
/// section text, which cite sources by ID); never page text or snippets (AGENTS.md rule 2). A piece that does not match
/// what the step would produce now is ignored, so a stale one is redone, never reused.
/// </summary>
public sealed class StepProgress(IBlobStore blobs, string runId, ILogger? log = null)
{
    /// <summary><see cref="FromPage"/> is false in a piece saved by 1.0.0, which could come from a search snippet, so it is not reused.</summary>
    private sealed record SavedFindings(string Url, IReadOnlyList<string> Findings)
    {
        public bool FromPage { get; init; }
    }

    private sealed record SavedSection(string Fingerprint, string Title, string Markdown);

    public async Task SaveFindingsAsync(Source source, IReadOnlyList<string> findings) =>
        await WriteAsync(FindingsKey(source), JsonSerializer.SerializeToUtf8Bytes(new SavedFindings(source.Url.ToString(), findings) { FromPage = true }, GannetJson.Options));

    public async Task<IReadOnlyList<string>?> GetFindingsAsync(Source source)
    {
        var saved = await ReadAsync<SavedFindings>(FindingsKey(source));
        return saved is not null && saved.FromPage && saved.Url == source.Url.ToString() ? saved.Findings : null;
    }

    /// <summary>The fingerprint of what a section is written from, so a saved section is reused only for the same input.</summary>
    public static string Fingerprint(string system, string user) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(system + "\n\u0001\n" + user)));

    public async Task SaveSectionAsync(int index, string fingerprint, ReportSection section) =>
        await WriteAsync(SectionKey(index), JsonSerializer.SerializeToUtf8Bytes(new SavedSection(fingerprint, section.Title, section.Markdown), GannetJson.Options));

    public async Task<ReportSection?> GetSectionAsync(int index, string fingerprint)
    {
        var saved = await ReadAsync<SavedSection>(SectionKey(index));
        return saved is not null && saved.Fingerprint == fingerprint ? new ReportSection(saved.Title, saved.Markdown) : null;
    }

    /// <summary>Progress only saves work, so a store that fails is logged and the run carries on without it.</summary>
    private async Task WriteAsync(string key, byte[] content)
    {
        try
        {
            await blobs.PutAsync(key, content, CancellationToken.None);
        }
        catch (Exception e)
        {
            log?.LogWarning(e, "Run {RunId}: saved progress could not be written to {Key}; the run goes on without it.", runId, key);
        }
    }

    private async Task<T?> ReadAsync<T>(string key) where T : class
    {
        try
        {
            var bytes = await blobs.GetAsync(key, CancellationToken.None);
            return bytes is null ? null : JsonSerializer.Deserialize<T>(bytes, GannetJson.Options);
        }
        catch (Exception e)
        {
            // A store failure or a blob that is not valid: treated as no saved progress.
            log?.LogWarning(e, "Run {RunId}: saved progress at {Key} could not be read; the step does that work again.", runId, key);
            return null;
        }
    }

    private string FindingsKey(Source source) => $"checkpoints/{runId}/progress/findings-{source.Id.Number}.json";

    private string SectionKey(int index) => $"checkpoints/{runId}/progress/section-{index}.json";
}
