using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Gannet.Research.Runs;
using Gannet.TestSupport;
using Gannet.Web.Api;
using Gannet.Web.Tests.Auth;
using Microsoft.AspNetCore.Http;

namespace Gannet.Web.Tests.Api;

public sealed class RunsApiTests : IDisposable
{
    private readonly GannetFactory factory = new(ApiKeyModeTests.Settings());

    public void Dispose() => factory.Dispose();

    private HttpClient Client(string key)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<JsonElement> StartAndFinishAsync(HttpClient client, string question = "How do gannets dive?")
    {
        var created = await client.PostAsJsonAsync("/api/runs", new { question });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonAsync(created)).GetProperty("id").GetString();
        // A wait returns at every change, and a run changes many times, so how many waits it takes depends on how fast the
        // run goes. Wait for the state that is needed (a finished run) and use the token only as a guard against a hang.
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        while (true)
        {
            var run = await JsonAsync(await client.GetAsync($"/api/runs/{id}?wait=10", guard.Token));
            if (run.GetProperty("status").GetString() is "completed" or "failed" or "cancelled")
            {
                return run;
            }
        }
    }

    [Fact]
    public async Task Start_then_wait_returns_the_completed_report()
    {
        var run = await StartAndFinishAsync(Client(ApiKeyModeTests.DanKey));

        Assert.Equal("completed", run.GetProperty("status").GetString());
        Assert.Contains("## References", run.GetProperty("report").GetProperty("markdown").GetString(), StringComparison.Ordinal);
        Assert.True(run.GetProperty("report").GetProperty("citationCoverage").GetDouble() > 0.9);
        Assert.EndsWith($"/api/runs/{run.GetProperty("id").GetString()}/events", run.GetProperty("links").GetProperty("events").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_run_of_other_owner_returns_404()
    {
        var run = await StartAndFinishAsync(Client(ApiKeyModeTests.DanKey));
        var id = run.GetProperty("id").GetString();
        var other = Client(ApiKeyModeTests.OtherKey);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/runs/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/runs/{id}?wait=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/runs/{id}/events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/runs/{id}/report")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/runs/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/runs/{id}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/runs/{id}")).StatusCode);
        Assert.Empty((await JsonAsync(await other.GetAsync("/api/runs?all=true"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await Client(ApiKeyModeTests.DanKey).GetAsync($"/api/runs/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("""{"question":"hi"}""", "3 to 2,000 characters")]
    [InlineData("{}", "3 to 2,000 characters")]
    [InlineData("""{"question":"How do gannets dive?","model":"gpt-9"}""", "There is no model called 'gpt-9'")]
    [InlineData("""{"question":"How do gannets dive?","citationStyle":"harvard"}""", "Unknown citation style")]
    public async Task Bad_input_is_400_with_the_reason(string body, string reason)
    {
        var response = await Client(ApiKeyModeTests.DanKey).PostAsync("/api/runs", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, (await JsonAsync(response)).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"question":5}""")]
    [InlineData("""{"rounds":"many","question":"How do gannets dive?"}""")]
    public async Task An_empty_or_malformed_body_is_400_in_gannets_own_words(string body)
    {
        var response = await Client(ApiKeyModeTests.DanKey).PostAsync("/api/runs", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.StartsWith("Send a JSON object like", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("System.", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("JSON value could not be converted", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_over_64_kilobytes_is_refused_without_starting_a_run()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var big = new StringContent("{\"question\":\"" + new string('x', 70 * 1024) + "\"}", System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/runs", big);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("64 KB", (await JsonAsync(response)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty((await JsonAsync(await client.GetAsync("/api/runs"))).EnumerateArray());
    }

    [Fact]
    public async Task A_body_over_the_limit_with_no_length_is_refused_too()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var chunked = new StreamContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"question\":\"" + new string('x', 70 * 1024) + "\"}")));
        chunked.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/runs") { Content = chunked };
        request.Headers.TransferEncodingChunked = true;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_report_format_is_400()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var run = await StartAndFinishAsync(client);
        var response = await client.GetAsync($"/api/runs/{run.GetProperty("id").GetString()}/report?format=pdf");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Unknown export format", (await JsonAsync(response)).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Events_stream_as_server_sent_events_and_end()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var run = await StartAndFinishAsync(client);
        var text = await client.GetStringAsync($"/api/runs/{run.GetProperty("id").GetString()}/events");

        Assert.Contains("event: plan-ready", text, StringComparison.Ordinal);
        Assert.Contains("event: run-finished", text, StringComparison.Ordinal);
        Assert.Contains("data: {\"type\":\"run-finished\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(ScriptedResearch.PageSentinel, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starting_a_run_says_where_it_is_in_the_location_header()
    {
        var created = await Client(ApiKeyModeTests.DanKey).PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var self = (await JsonAsync(created)).GetProperty("links").GetProperty("self").GetString();
        Assert.Equal(self, created.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_list_of_readers_that_is_too_long_or_repeats_one_is_400()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var many = await client.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?", readers = Enumerable.Range(0, 100).Select(i => $"r{i}") });
        var twice = await client.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?", readers = new[] { "builtin", "BUILTIN" } });

        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
        Assert.Empty((await JsonAsync(await client.GetAsync("/api/runs"))).EnumerateArray());
    }

    [Theory]
    [InlineData("md", "text/markdown")]
    [InlineData("html", "text/html")]
    [InlineData("txt", "text/plain")]
    public async Task Exports_forbid_content_sniffing_inline_and_as_a_download(string format, string mediaType)
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var id = (await StartAndFinishAsync(client)).GetProperty("id").GetString();

        foreach (var download in new[] { "false", "true" })
        {
            var response = await client.GetAsync($"/api/runs/{id}/report?format={format}&download={download}");
            Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        }
    }

    [Fact]
    public async Task A_client_that_disconnects_mid_stream_ends_the_stream_without_an_error()
    {
        using var cts = new CancellationTokenSource();
        var first = new TaskCompletionSource();
        var items = ApiEndpoints.Stream(Hang(first, cts.Token), cts.Token);
        var seen = new List<string?>();

        await foreach (var item in items.WithCancellation(CancellationToken.None))
        {
            seen.Add(item.EventType);
            first.SetResult();
            cts.Cancel();
        }

        Assert.Equal(["run-started"], seen);
    }

    private static async IAsyncEnumerable<Gannet.Core.Events.RunEvent> Hang(TaskCompletionSource first, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return new Gannet.Core.Events.RunStarted(Gannet.Core.Domain.ResearchMode.Agent, "m", "f", "s", ["builtin"], false);
        await first.Task;
        await new TaskCompletionSource().Task.WaitAsync(ct);
    }

    [Theory]
    [InlineData("md", "text/markdown")]
    [InlineData("html", "text/html")]
    [InlineData("txt", "text/plain")]
    public async Task Report_exports_in_three_formats(string format, string mediaType)
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var run = await StartAndFinishAsync(client);
        var response = await client.GetAsync($"/api/runs/{run.GetProperty("id").GetString()}/report?format={format}");
        Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Asking_again_says_so()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var first = await StartAndFinishAsync(client);
        var second = await JsonAsync(await client.PostAsJsonAsync("/api/runs", new { question = "how do GANNETS dive" }));
        Assert.Equal(first.GetProperty("id").GetString(), second.GetProperty("askedBefore").GetProperty("id").GetString());
    }

    [Fact]
    public async Task Services_and_the_openapi_document_are_served()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var response = await client.GetAsync("/api/services");
        var text = await response.Content.ReadAsStringAsync();
        var services = JsonDocument.Parse(text).RootElement;
        Assert.Equal("fake", services.GetProperty("search")[0].GetProperty("name").GetString());
        Assert.DoesNotContain("apiKey", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ApiKeyModeTests.DanKey, text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);
    }

    [Fact]
    public async Task Cancel_and_resume_answer_409_when_the_run_is_finished()
    {
        var client = Client(ApiKeyModeTests.DanKey);
        var id = (await StartAndFinishAsync(client)).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/runs/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/runs/{id}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/runs/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/runs/{id}")).StatusCode);
    }

    [Fact]
    public async Task Wait_returns_early_when_the_run_changes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.World.ExtractGate = gate;
        var client = Client(ApiKeyModeTests.DanKey);
        var created = await client.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?" });
        var id = (await JsonAsync(created)).GetProperty("id").GetString();
        await factory.World.ExtractStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var waiting = client.GetAsync($"/api/runs/{id}?wait=60");
        gate.SetResult();
        var response = await waiting.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual("queued", (await JsonAsync(response)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_not_signed_in_principal_is_401_not_500()
    {
        var context = new DefaultHttpContext();
        var filter = new SignedInFilter();
        var result = await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(context),
            _ =>
            {
                CallerFactory.From(new ClaimsPrincipal(new ClaimsIdentity()));
                return ValueTask.FromResult<object?>(Results.Ok());
            });

        var response = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_store_permission_fault_is_not_turned_into_401()
    {
        var filter = new SignedInFilter();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(new DefaultHttpContext()),
            _ => throw new UnauthorizedAccessException("data folder")));
    }

    [Fact]
    public async Task The_openapi_document_needs_sign_in()
    {
        var anonymous = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client(ApiKeyModeTests.DanKey).GetAsync("/openapi/v1.json")).StatusCode);
    }

    [Theory]
    [InlineData("""{"question":"How do gannets dive?","rounds":-1}""", "Rounds must be 0 to 3.")]
    [InlineData("""{"question":"How do gannets dive?","rounds":4}""", "Rounds must be 0 to 3.")]
    [InlineData("""{"question":"How do gannets dive?","maxSearches":0}""", "MaxSearches must be 1 to 30.")]
    [InlineData("""{"question":"How do gannets dive?","maxPages":41}""", "MaxPages must be 0 to 40.")]
    [InlineData("""{"question":"How do gannets dive?","maxSections":13}""", "MaxSections must be 1 to 12.")]
    public async Task Budget_values_out_of_range_are_400(string body, string reason)
    {
        var response = await Client(ApiKeyModeTests.DanKey).PostAsync("/api/runs", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, (await JsonAsync(response)).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_admin_listing_all_runs_sees_their_owners()
    {
        const string adminKey = "gnt_testadminkeytestadminkeytestadm12";
        var settings = ApiKeyModeTests.Settings();
        settings["Gannet:Auth:ApiKeys:2:Name"] = "admin-person";
        settings["Gannet:Auth:ApiKeys:2:Sha256"] = Gannet.Core.Security.ApiKeys.Hash(adminKey);
        using var admin = new GannetFactory(settings);
        var dan = admin.CreateClient();
        dan.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKeyModeTests.DanKey);
        var created = await dan.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var client = admin.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminKey);
        var list = await JsonAsync(await client.GetAsync("/api/runs?all=true"));
        Assert.Equal("dan", list[0].GetProperty("owner").GetString());
    }
}
