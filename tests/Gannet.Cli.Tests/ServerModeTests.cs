using System.Net.Http.Headers;
using Gannet.Cli;
using Gannet.Cli.Remote;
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
    public async Task A_bad_report_format_is_exit_2_with_the_servers_reason()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?", "--format", "pdf", "--server", Address]);
        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("gannet:", stderr.ToString(), StringComparison.Ordinal);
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

        Assert.NotEqual(ExitCodes.Ok, code);
        Assert.Contains("--server needs an address", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_exit_1()
    {
        var app = new CliApp(stdout, stderr, () => throw new InvalidOperationException("no host"), uri => GannetApiClient.CreateHttpClient(uri, _ => null));
        var code = await app.RunAsync(["services", "--server", "http://127.0.0.1:1"]);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("could not reach", stderr.ToString(), StringComparison.Ordinal);
    }
}
