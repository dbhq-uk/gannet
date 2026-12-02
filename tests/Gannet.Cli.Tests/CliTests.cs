using System.Text.Json;
using Gannet.Cli;
using Gannet.Core.Domain;
using Gannet.Core.Models;
using Gannet.Core.Security;
using Gannet.Core.Storage;
using Gannet.TestSupport;
using Microsoft.Extensions.Configuration;

namespace Gannet.Cli.Tests;

public sealed class CliTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly string storage = Path.Combine(Path.GetTempPath(), "gannet-cli-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedResearch world = new();
    private readonly StringWriter stdout = new();
    private readonly StringWriter stderr = new();

    public void Dispose()
    {
        if (Directory.Exists(storage))
        {
            Directory.Delete(storage, true);
        }
    }

    private CliApp App() => new(stdout, stderr, () => CliHost.Build(
        c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gannet:Storage:Path"] = storage,
            ["Gannet:Budget:MaxRounds"] = "0",
        }),
        s => ScriptedServices.Register(s, world, new ModelCapabilities(8192, false))));

    [Fact]
    public async Task Research_prints_the_report_to_stdout_and_progress_to_stderr()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?"]);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("# How do gannets dive?", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("## References", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("plan: 2 searches, 2 sections", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("report ready:", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Html_report_goes_to_a_file()
    {
        var file = Path.Combine(storage, "report.html");
        Directory.CreateDirectory(storage);

        var code = await App().RunAsync(["research", "How do gannets dive?", "--format", "html", "--out", file]);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.StartsWith("<!DOCTYPE html>", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        Assert.Equal(string.Empty, stdout.ToString());
    }

    [Fact]
    public async Task Unknown_model_is_bad_input_with_the_reason()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?", "--model", "gpt-9"]);
        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("There is no model called 'gpt-9'", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_input_messages_do_not_carry_the_parameter_name()
    {
        var code = await App().RunAsync(["research", "hi"]);
        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Equal("gannet: Ask a question of 3 to 2,000 characters." + Environment.NewLine, stderr.ToString());
    }

    [Fact]
    public async Task Unknown_format_is_bad_input_before_any_work_starts()
    {
        var code = await App().RunAsync(["research", "How do gannets dive?", "--format", "pdf"]);
        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Contains("Unknown export format 'pdf'", stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(world.Search.Queries);
    }

    [Fact]
    public async Task Out_into_a_missing_folder_is_a_plain_message_and_a_failed_exit()
    {
        var file = Path.Combine(storage, "no-such-folder", "report.md");

        var code = await App().RunAsync(["research", "How do gannets dive?", "--out", file]);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.StartsWith("gannet: could not write the report to ", stderr.ToString().Split('\n').Last(l => l.StartsWith("gannet:", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asking_again_mentions_the_earlier_run()
    {
        await App().RunAsync(["research", "How do gannets dive?"]);
        stderr.GetStringBuilder().Clear();

        await App().RunAsync(["research", "how do gannets DIVE"]);

        Assert.Contains("You asked this on", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runs_list_show_and_export()
    {
        await App().RunAsync(["research", "How do gannets dive?"]);
        stdout.GetStringBuilder().Clear();

        await App().RunAsync(["runs", "list"]);
        var id = stdout.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).First(t => t.StartsWith("r_", StringComparison.Ordinal));
        Assert.Contains("completed", stdout.ToString(), StringComparison.Ordinal);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["runs", "show", id]));
        Assert.Contains("Question: How do gannets dive?", stdout.ToString(), StringComparison.Ordinal);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["runs", "export", id, "--format", "txt"]));
        Assert.DoesNotContain("## ", stdout.ToString(), StringComparison.Ordinal);

        Assert.Equal(ExitCodes.BadInput, await App().RunAsync(["runs", "show", "r_doesnotexist"]));
    }

    [Fact]
    public async Task Services_lists_what_is_configured()
    {
        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["services"]));
        Assert.Contains("scripted", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("fake", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("builtin", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keys_new_output_is_a_contract_key_on_line_2_and_json_on_line_5()
    {
        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["keys", "new", "laptop"]));
        var lines = stdout.ToString().Split('\n');

        var key = lines[1].Trim();
        Assert.StartsWith("gnt_", key, StringComparison.Ordinal);
        Assert.Equal(36, key.Length);

        using var json = JsonDocument.Parse(lines[4]);
        Assert.Equal("laptop", json.RootElement.GetProperty("Name").GetString());
        var sha = json.RootElement.GetProperty("Sha256").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", sha);
        Assert.Equal(ApiKeys.Hash(key), sha);
        Assert.Contains("\"Sha256\": \"" + sha + "\"", lines[4], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("local")]
    [InlineData("LOCAL")]
    [InlineData(" local ")]
    public async Task Keys_new_refuses_an_empty_or_reserved_name_with_exit_2_and_nothing_on_stdout(string name)
    {
        var code = await App().RunAsync(["keys", "new", name]);

        Assert.Equal(ExitCodes.BadInput, code);
        Assert.Equal(2, code);
        Assert.Equal(string.Empty, stdout.ToString());
        Assert.StartsWith("gannet: ", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keys_new_trims_the_name_it_prints()
    {
        Assert.Equal(ExitCodes.Ok, await App().RunAsync(["keys", "new", "  laptop  "]));

        using var json = JsonDocument.Parse(stdout.ToString().Split('\n')[4]);
        Assert.Equal("laptop", json.RootElement.GetProperty("Name").GetString());
    }

    [Theory]
    [InlineData("research")]
    [InlineData("research|q|--no-such-option")]
    public async Task A_parse_error_is_exit_1_with_a_message_on_stderr_and_nothing_on_stdout(string line)
    {
        var code = await App().RunAsync(line.Split('|'));

        Assert.Equal(1, code); // System.CommandLine's exit code for a parse error; 2 is gannet's own bad input
        Assert.NotEqual(ExitCodes.BadInput, code);
        Assert.NotEqual(string.Empty, stderr.ToString());
        Assert.Equal(string.Empty, stdout.ToString());
    }

    [Fact]
    public async Task Cancelling_the_token_stops_the_run_and_exits_stopped()
    {
        var gate = new TaskCompletionSource();
        world.ExtractGate = gate;
        using var cts = new CancellationTokenSource();

        var running = App().RunAsync(["research", "How do gannets dive?"], cts.Token);
        await world.ExtractStarted.Task.WaitAsync(Limit);
        await cts.CancelAsync();
        var code = await running.WaitAsync(Limit);

        Assert.Equal(ExitCodes.Stopped, code);
        Assert.Contains("Cancelled.", stderr.ToString(), StringComparison.Ordinal);
        var store = new RunStore(new LocalDiskBlobStore(storage), TimeProvider.System);
        var saved = Assert.Single(await store.ListAsync("local", CancellationToken.None));
        Assert.Equal(RunStatus.Cancelled, saved.Status);
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_cli_run_never_writes_page_text_to_disk()
    {
        await App().RunAsync(["research", "How do gannets dive?"]);

        foreach (var file in Directory.EnumerateFiles(storage, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(ScriptedResearch.PageSentinel, await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        }
    }
}
