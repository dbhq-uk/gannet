using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Research.Runs;

namespace Gannet.Cli.Remote;

/// <summary>The CLI's client for a running gannet's REST API.</summary>
public sealed class GannetApiClient
{
    public const string KeyVariable = "GANNET_API_KEY";

    private readonly HttpClient http;

    public GannetApiClient(HttpClient http)
    {
        // Relative paths keep a path prefix (https://host/gannet) only when the base address ends with a slash.
        if (http.BaseAddress is { } address && !address.AbsolutePath.EndsWith('/'))
        {
            http.BaseAddress = new UriBuilder(address) { Path = address.AbsolutePath + "/" }.Uri;
        }

        this.http = http;
    }

    public static HttpClient CreateHttpClient(Uri server) => CreateHttpClient(server, Environment.GetEnvironmentVariable);

    /// <summary>The key comes from the environment only, never from a flag, because flags end up in shell history.</summary>
    internal static HttpClient CreateHttpClient(Uri server, Func<string, string?> environment)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = server, Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("gannet-cli/1.0");
        var key = environment(KeyVariable);
        if (!string.IsNullOrWhiteSpace(key))
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", key.Trim());
        }

        return client;
    }

    public async Task<RunDto> StartAsync(StartRunBody body, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("api/runs", body, GannetJson.Options, ct);
        await EnsureAsync(response, ct, runRoute: false);
        return (await response.Content.ReadFromJsonAsync<RunDto>(GannetJson.Options, ct))!;
    }

    public async IAsyncEnumerable<RunEvent> EventsAsync(string id, [EnumeratorCancellation] CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/runs/{Uri.EscapeDataString(id)}/events");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureAsync(response, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(ct))
        {
            if (string.IsNullOrWhiteSpace(item.Data))
            {
                continue;
            }

            var e = JsonSerializer.Deserialize<RunEvent>(item.Data, GannetJson.Options)!;
            yield return e;

            // The server ends the stream when the run ends. Stop here too, so a stream left open cannot hang the CLI.
            if (e is RunFinished)
            {
                yield break;
            }
        }
    }

    public async Task<RunDto?> GetAsync(string id, CancellationToken ct)
    {
        using var response = await http.GetAsync($"api/runs/{Uri.EscapeDataString(id)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<RunDto>(GannetJson.Options, ct);
    }

    public async Task<string> ReportAsync(string id, string format, CancellationToken ct)
    {
        using var response = await http.GetAsync($"api/runs/{Uri.EscapeDataString(id)}/report?format={Uri.EscapeDataString(format)}", ct);
        await EnsureAsync(response, ct);
        return await response.Content.ReadAsStringAsync(ct);
    }

    public async Task<IReadOnlyList<RunSummaryDto>> ListAsync(bool all, CancellationToken ct)
    {
        using var response = await http.GetAsync($"api/runs?all={(all ? "true" : "false")}", ct);
        await EnsureAsync(response, ct, runRoute: false);
        return await response.Content.ReadFromJsonAsync<List<RunSummaryDto>>(GannetJson.Options, ct) ?? [];
    }

    public async Task<ServicesDto> ServicesAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync("api/services", ct);
        await EnsureAsync(response, ct, runRoute: false);
        return (await response.Content.ReadFromJsonAsync<ServicesDto>(GannetJson.Options, ct))!;
    }

    public async Task CancelAsync(string id, CancellationToken ct)
    {
        // A run that has already finished answers 409; either way there is nothing more to do.
        using var response = await http.PostAsync($"api/runs/{Uri.EscapeDataString(id)}/cancel", null, ct);
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct, bool runRoute = true)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.BadRequest:
                var detail = await ProblemDetailAsync(response, ct);
                throw new ArgumentException(detail ?? "The server rejected the request.");
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                throw new InvalidOperationException($"The server refused the request ({(int)response.StatusCode}). Set {KeyVariable} to an API key the server accepts.");
            case HttpStatusCode.NotFound:
                throw new ArgumentException(runRoute
                    ? "The server has no such run."
                    : "That address does not look like a gannet server (it answered 404 for the API). Check --server.");
            default:
                response.EnsureSuccessStatusCode();
                break;
        }
    }

    private static async Task<string?> ProblemDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
