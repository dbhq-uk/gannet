using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gannet.Cli;
using Gannet.Cli.Remote;
using Gannet.Core.Domain;
using Gannet.Core.Events;
using Gannet.Core.Json;
using Gannet.Web.Tests;
using Gannet.Web.Tests.Auth;

namespace Gannet.Cli.Tests;

public sealed class ServerModeTests : IDisposable
{
    private const string Address = "http://gannet.test";

    private readonly GannetFactory server = new([]);
    private readonly GannetFactory keyed = new(ApiKeyModeTests.Settings());
    private readonly StringWriter stdout = new();
    private readonly StringWriter stderr = new();

    public void Dispose()
    {
        server.Dispose();
        keyed.Dispose();
    }

    private CliApp App() => new(stdout, stderr, () => throw new InvalidOperationException("Server mode must not start a local host."), _ => server.CreateClient());

    private CliApp KeyedApp(string? key) => new(stdout, stderr, () => throw new InvalidOperationException("Server mode must not start a local host."), _ =>
    {
        var client = keyed.CreateClient(new() { AllowAutoRedirect = false });
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return client;
    });

    private async Task<string> FirstRunIdAsync(CliApp app)
    {
        stdout.GetStringBuilder().Clear();
        await app.RunAsync(["runs", "list", "--server", Address]);
        return stdout.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }

    [Fact]
    public async Task Research_runs_on_the_server_and_prints_the_report_here()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?", "--server", Address]);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("## References", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("plan: 2 searches, 2 sections", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runs_and_services_work_against_the_server()
    {
        await App().RunAsync(["research", "How do gannets dive?", "--server", Address]);
        stdout.GetStringBuilder().Clear();

        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["runs", "list", "--server", Address]));
        Assert.Contains("completed", stdout.ToString(), StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["services", "--server", Address]));
        Assert.Contains("fake", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runs_show_and_export_work_against_the_server()
    {
        var app = App();
        await app.RunAsync(["research", "How do gannets dive?", "--server", Address]);
        var id = await FirstRunIdAsync(app);
        stdout.GetStringBuilder().Clear();

        Assert.Equal(ExitCodes.Ok, await app.RunAsync(["runs", "show", id, "--server", Address]));
        Assert.Contains("Question: How do gannets dive?", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("## References", stdout.ToString(), StringComparison.Ordinal);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await app.RunAsync(["runs", "export", id, "--format", "html", "--server", Address]));
        Assert.Contains("<html", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_run_the_server_does_not_have_is_the_servers_no_such_run()
    {
        var code = await App().RunAsync(["runs", "show", "r_doesnotexist1", "--server", Address]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("The server has no such run.", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.BadInput, await App().RunAsync(["runs", "export", "r_doesnotexist1", "--server", Address]));
    }

    [Fact]
    public async Task Bad_input_from_the_server_is_exit_2_with_its_reason()
    {
        var code = await App().RunAsync(["research", "hi", "--server", Address]);
        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("3 to 2,000 characters", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_report_format_is_rejected_here_before_a_run_starts()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?", "--format", "pdf", "--server", Address]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.StartsWith("gannet: ", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("pdf", stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(await ListRunIdsAsync());
    }

    private async Task<IReadOnlyList<string>> ListRunIdsAsync()
    {
        using var client = server.CreateClient();
        var runs = await client.GetFromJsonAsync<JsonElement>("/api/runs");
        return [.. runs.EnumerateArray().Select(r => r.GetProperty("id").GetString()!)];
    }

    [Theory]
    [InlineData(null)]
    [InlineData("gnt_wrong")]
    public async Task A_missing_or_wrong_key_says_which_variable_to_set(string? key)
    {
        var code = await KeyedApp(key).RunAsync(["services", "--server", Address]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("GANNET_API_KEY", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("gnt_wrong", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_right_key_works_and_the_run_is_listed_for_its_owner()
    {
        var app = KeyedApp(ApiKeyModeTests.DanKey);
        Assert.Equal(ExitCodes.Ok, await app.RunAsync(["research", "How do gannets dive?", "--server", Address]));
        stdout.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await app.RunAsync(["runs", "list", "--server", Address]));
        Assert.Contains("completed", stdout.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKeyModeTests.DanKey, stderr.ToString() + stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_users_run_is_the_same_no_such_run_as_a_missing_one()
    {
        var id = await StartAsDanAsync();
        var code = await KeyedApp(ApiKeyModeTests.OtherKey).RunAsync(["runs", "show", id, "--server", Address]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("The server has no such run.", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.BadInput, await KeyedApp(ApiKeyModeTests.OtherKey).RunAsync(["runs", "export", id, "--server", Address]));
    }

    private async Task<string> StartAsDanAsync()
    {
        var app = KeyedApp(ApiKeyModeTests.DanKey);
        await app.RunAsync(["research", "How do gannets dive?", "--server", Address]);
        return await FirstRunIdAsync(app);
    }

    [Fact]
    public void The_key_comes_from_the_environment_as_a_bearer_token()
    {
        using var with = GannetApiClient.CreateHttpClient(new Uri(Address), name => name == "GANNET_API_KEY" ? "gnt_abc" : null);
        Assert.Equal("Bearer", with.DefaultRequestHeaders.Authorization?.Scheme);
        Assert.Equal("gnt_abc", with.DefaultRequestHeaders.Authorization?.Parameter);

        using var without = GannetApiClient.CreateHttpClient(new Uri(Address), _ => null);
        Assert.Null(without.DefaultRequestHeaders.Authorization);

        using var blank = GannetApiClient.CreateHttpClient(new Uri(Address), _ => "  ");
        Assert.Null(blank.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public async Task A_server_address_that_is_not_a_web_address_is_refused_before_anything_runs()
    {
        var code = await App().RunAsync(["services", "--server", "not-an-address"]);

        Assert.Equal(1, code); // System.CommandLine's exit code for a parse error
        Assert.Contains("--server needs an address like https://gannet.example.com", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_exit_1()
    {
        var app = new CliApp(stdout, stderr, () => throw new InvalidOperationException("no host"), uri => GannetApiClient.CreateHttpClient(uri, _ => null));
        var code = await app.RunAsync(["services", "--server", "http://127.0.0.1:1"]);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("could not reach", stderr.ToString(), StringComparison.Ordinal);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request));
    }

    private CliApp StubApp(Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        new(stdout, stderr, () => throw new InvalidOperationException("no host"), _ => new HttpClient(new StubHandler(reply)) { BaseAddress = new Uri(Address) });

    [Fact]
    public async Task A_404_on_a_non_run_route_says_the_address_is_not_a_gannet_server()
    {
        var code = await StubApp(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).RunAsync(["services", "--server", Address]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("does not look like a gannet server", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("no such run", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.TooManyRequests, "429")]
    [InlineData(HttpStatusCode.Found, "302")]
    public async Task An_answer_that_is_not_a_success_prints_its_status_not_could_not_reach(HttpStatusCode status, string number)
    {
        var code = await StubApp(_ => new HttpResponseMessage(status)).RunAsync(["runs", "list", "--server", Address]);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains($"the server answered {number}", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("could not reach", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_event_with_no_data_is_skipped()
    {
        var finished = JsonSerializer.Serialize<RunEvent>(new RunFinished(RunStatus.Completed, null), GannetJson.Options);
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"event: ping\ndata: \n\nevent: run-finished\ndata: {finished}\n\n", System.Text.Encoding.UTF8, "text/event-stream"),
        }))
        { BaseAddress = new Uri(Address) };

        var events = new List<RunEvent>();
        await foreach (var e in new GannetApiClient(http).EventsAsync("r_x", CancellationToken.None))
        {
            events.Add(e);
        }

        Assert.IsType<RunFinished>(Assert.Single(events));
    }

    [Fact]
    public async Task Ctrl_c_cancels_the_run_on_the_server_and_says_so()
    {
        server.World.ExtractGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var errors = new CancelOnFirstLine(cts);
        var app = new CliApp(stdout, errors, () => throw new InvalidOperationException("no host"), _ => server.CreateClient());

        var code = await app.RunAsync(["research", "How do gannets dive?", "--server", Address], cts.Token);

        Assert.Equal(ExitCodes.Stopped, code);
        Assert.Contains("Cancelled.", errors.ToString(), StringComparison.Ordinal);
        var id = Assert.Single(await ListRunIdsAsync());
        using var client = server.CreateClient();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        while (true)
        {
            var run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}?wait=10", guard.Token);
            var status = run.GetProperty("status").GetString();
            if (status is "completed" or "failed" or "cancelled" or "interrupted")
            {
                Assert.Equal("cancelled", status);
                return;
            }
        }
    }

    [Fact]
    public async Task Ctrl_c_before_the_run_starts_says_cancelled_with_no_unhandled_exception()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var code = await App().RunAsync(["research", "How do gannets dive?", "--server", Address], cts.Token);

        Assert.Equal(ExitCodes.Stopped, code);
        Assert.Contains("Cancelled.", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled", stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Passes calls to the server, except that the events stream presses Ctrl+C and then, like the cancel call, never answers.</summary>
    private sealed class NeverAnswers(CancellationTokenSource ctrlC) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/events", StringComparison.Ordinal))
            {
                await ctrlC.CancelAsync();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (path.EndsWith("/cancel", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task A_cancel_call_the_server_never_answers_is_given_up_on_and_the_command_still_stops()
    {
        using var cts = new CancellationTokenSource();
        var app = new CliApp(stdout, stderr, () => throw new InvalidOperationException("no host"), _ => server.CreateDefaultClient(new NeverAnswers(cts)))
        {
            CancelBound = TimeSpan.FromMilliseconds(50),
        };

        var code = await app.RunAsync(["research", "How do gannets dive?", "--server", Address], cts.Token);

        Assert.Equal(ExitCodes.Stopped, code);
        Assert.Contains("Cancelled.", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://host.example/gannet", "https://host.example/gannet/api/runs")]
    [InlineData("https://host.example/gannet/", "https://host.example/gannet/api/runs")]
    [InlineData("https://host.example", "https://host.example/api/runs")]
    public async Task A_path_prefix_on_the_server_address_is_kept(string server, string expected)
    {
        Uri? seen = null;
        using var http = new HttpClient(new StubHandler(request =>
        {
            seen = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<string>()) };
        }))
        { BaseAddress = new Uri(server) };

        await new GannetApiClient(http).ListAsync(false, CancellationToken.None);

        Assert.Equal(expected, seen!.GetLeftPart(UriPartial.Path));
    }

    /// <summary>A standard-error writer that presses Ctrl+C when the first progress line is printed.</summary>
    private sealed class CancelOnFirstLine(CancellationTokenSource cts) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            cts.Cancel();
        }
    }
}
