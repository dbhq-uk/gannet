using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Gannet.Core.Events;
using Gannet.Research.Runs;
using Gannet.Web.Tests.Auth;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Gannet.Web.Tests.Mcp;

public sealed class McpHttpTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly GannetFactory factory = new(ApiKeyModeTests.Settings());

    public void Dispose() => factory.Dispose();

    private async Task<McpClient> ConnectAsync(string key, GannetFactory? host = null)
    {
        var http = (host ?? factory).CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http, null, false);
        return await McpClient.CreateAsync(transport);
    }

    private static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().First().Text;

    private static JsonElement Json(CallToolResult result) => JsonDocument.Parse(Text(result)).RootElement;

    private static Task<CallToolResult> StartAsync(McpClient client, string question = "How do gannets dive?") =>
        client.CallToolAsync("start_research", new Dictionary<string, object?> { ["question"] = question }).AsTask();

    /// <summary>Waits for a finished run. A wait returns at every change, so the number of calls depends on speed; the token only guards against a hang.</summary>
    private static async Task<string> UntilFinishedAsync(McpClient client, string runId)
    {
        using var guard = new CancellationTokenSource(Limit);
        while (true)
        {
            var text = Text(await client.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId, ["waitSeconds"] = 10 }, cancellationToken: guard.Token));
            if (JsonDocument.Parse(text).RootElement.GetProperty("status").GetString() is "completed" or "failed" or "cancelled")
            {
                return text;
            }
        }
    }

    [Fact]
    public async Task Without_a_key_mcp_is_401()
    {
        var response = await factory.CreateClient().PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_key_is_401_not_a_redirect()
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "gnt_wrong");
        var response = await client.PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Lists_the_four_tools()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var tools = await client.ListToolsAsync();
        Assert.Equal(["get_research", "list_runs", "list_services", "start_research"], tools.Select(t => t.Name).Order());
    }

    [Fact]
    public async Task Parameters_are_camel_case()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var tools = (await client.ListToolsAsync()).ToDictionary(t => t.Name);
        var get = tools["get_research"].JsonSchema.GetProperty("properties");
        Assert.True(get.TryGetProperty("runId", out _));
        Assert.True(get.TryGetProperty("waitSeconds", out _));
        Assert.True(tools["start_research"].JsonSchema.GetProperty("properties").TryGetProperty("fastModel", out _));
    }

    [Fact]
    public async Task Start_then_get_with_wait_returns_the_report()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var started = Json(await StartAsync(client));
        var runId = started.GetProperty("runId").GetString();
        Assert.Contains("get_research", started.GetProperty("next").GetString(), StringComparison.Ordinal);

        var run = JsonDocument.Parse(await UntilFinishedAsync(client, runId!)).RootElement;

        Assert.Equal("completed", run.GetProperty("status").GetString());
        Assert.Contains("## References", run.GetProperty("report").GetProperty("markdown").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_owners_run_is_not_found_and_bad_input_is_an_error()
    {
        await using var dan = await ConnectAsync(ApiKeyModeTests.DanKey);
        var runId = Json(await StartAsync(dan)).GetProperty("runId").GetString();

        await using var other = await ConnectAsync(ApiKeyModeTests.OtherKey);
        var missing = await other.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId });
        Assert.True(missing.IsError);
        Assert.Contains($"There is no run '{runId}'.", Text(missing), StringComparison.Ordinal);
        Assert.Empty(Json(await other.CallToolAsync("list_runs", new Dictionary<string, object?>())).GetProperty("runs").EnumerateArray());
        Assert.Single(Json(await dan.CallToolAsync("list_runs", new Dictionary<string, object?>())).GetProperty("runs").EnumerateArray());

        var bad = await StartAsync(dan, "hi");
        Assert.True(bad.IsError);
        Assert.EndsWith(": Ask a question of 3 to 2,000 characters.", Text(bad), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_admin_sees_another_owners_run()
    {
        const string adminKey = "gnt_testadminkeytestadminkeytestadm12";
        var settings = ApiKeyModeTests.Settings();
        settings["Gannet:Auth:ApiKeys:2:Name"] = "admin-person";
        settings["Gannet:Auth:ApiKeys:2:Sha256"] = Gannet.Core.Security.ApiKeys.Hash(adminKey);
        using var host = new GannetFactory(settings);
        await using var dan = await ConnectAsync(ApiKeyModeTests.DanKey, host);
        var runId = Json(await StartAsync(dan)).GetProperty("runId").GetString();

        await using var admin = await ConnectAsync(adminKey, host);
        var run = await admin.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId });
        Assert.NotEqual(true, run.IsError);
        Assert.Equal("dan", Json(run).GetProperty("owner").GetString());
    }

    [Fact]
    public async Task Unknown_model_and_out_of_range_rounds_are_clean_messages()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);

        var model = await client.CallToolAsync("start_research", new Dictionary<string, object?> { ["question"] = "How do gannets dive?", ["model"] = "gpt-9" });
        Assert.True(model.IsError);
        Assert.Contains("There is no model called 'gpt-9'", Text(model), StringComparison.Ordinal);

        var rounds = await client.CallToolAsync("start_research", new Dictionary<string, object?> { ["question"] = "How do gannets dive?", ["rounds"] = 4 });
        Assert.True(rounds.IsError);
        Assert.EndsWith(": Rounds must be 0 to 3.", Text(rounds), StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", Text(rounds), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_api_gives_the_same_clean_message_for_rounds()
    {
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKeyModeTests.DanKey);
        var response = await http.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?", rounds = 4 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var detail = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString();
        Assert.Equal("Rounds must be 0 to 3.", detail);
    }

    [Fact]
    public async Task List_services_names_the_configured_services_and_no_keys()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var text = Text(await client.CallToolAsync("list_services", new Dictionary<string, object?>()));
        Assert.Contains("\"models\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("gnt_", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiKey", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Results_hold_no_search_or_page_text_until_the_report()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var started = Text(await StartAsync(client));
        Assert.DoesNotContain(Gannet.TestSupport.ScriptedResearch.PageSentinel, started, StringComparison.Ordinal);
        var runId = JsonDocument.Parse(started).RootElement.GetProperty("runId").GetString();

        var last = await UntilFinishedAsync(client, runId!);

        Assert.DoesNotContain(Gannet.TestSupport.ScriptedResearch.PageSentinel, last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_public_url_the_live_link_uses_the_request_host()
    {
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var started = Json(await StartAsync(client));
        var runId = started.GetProperty("runId").GetString();
        Assert.Equal($"http://localhost/runs/{runId}", started.GetProperty("liveUrl").GetString());

        var run = Json(await client.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId }));
        Assert.Equal($"http://localhost/api/runs/{runId}", run.GetProperty("links").GetProperty("self").GetString());
        Assert.Equal($"http://localhost/runs/{runId}", run.GetProperty("links").GetProperty("live").GetString());
    }

    [Fact]
    public async Task With_a_public_url_the_live_link_uses_it()
    {
        var settings = ApiKeyModeTests.Settings();
        settings["Gannet:PublicUrl"] = "https://gannet.example.test/";
        using var host = new GannetFactory(settings);
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey, host);
        var started = Json(await StartAsync(client));
        var runId = started.GetProperty("runId").GetString();
        Assert.Equal($"https://gannet.example.test/runs/{runId}", started.GetProperty("liveUrl").GetString());

        var run = Json(await client.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId }));
        Assert.Equal($"https://gannet.example.test/api/runs/{runId}", run.GetProperty("links").GetProperty("self").GetString());
    }

    [Fact]
    public async Task Wait_holds_the_call_open_until_the_run_changes()
    {
        var gate = new TaskCompletionSource();
        factory.World.ExtractGate = gate;
        await using var client = await ConnectAsync(ApiKeyModeTests.DanKey);
        var runId = Json(await StartAsync(client)).GetProperty("runId").GetString()!;
        await factory.World.ExtractStarted.Task.WaitAsync(Limit);
        await SettledAtExtractAsync(runId);

        var waiting = client.CallToolAsync("get_research", new Dictionary<string, object?> { ["runId"] = runId, ["waitSeconds"] = 60 }).AsTask();
        await Task.Yield();
        Assert.False(waiting.IsCompleted);
        gate.TrySetResult();

        var result = await waiting.WaitAsync(Limit);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal(runId, Json(result).GetProperty("id").GetString());
    }

    private async Task SettledAtExtractAsync(string id)
    {
        var service = factory.Services.GetRequiredService<IRunService>();
        var seen = new List<RunEvent>();
        using var limit = new CancellationTokenSource(Limit);
        await foreach (var e in service.WatchAsync(id, new Caller("dan", false), limit.Token))
        {
            seen.Add(e);
            var included = seen.OfType<SourceScored>().Where(s => s.Included).Select(s => s.Source).ToList();
            if (included.Count > 0 && included.All(source => seen.Any(x => x is ChatEntry { Kind: ChatEntryKind.Input } entry && entry.Chat == $"read-{source}")))
            {
                return;
            }
        }

        throw new InvalidOperationException($"Run {id} ended before it reached the extract step.");
    }
}
