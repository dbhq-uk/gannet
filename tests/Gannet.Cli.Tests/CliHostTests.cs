using Gannet.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Gannet.Cli.Tests;

public sealed class CliHostTests
{
    /// <summary>
    /// The CLI must never resume another process's interrupted runs just because it started. The positive control, that a host with
    /// ResumeOnStart on does resume, is RunServiceTests.Startup_resumes_interrupted_runs (and A_host_that_does_not_resume_leaves_interrupted_runs_alone).
    /// </summary>
    [Fact]
    public void The_cli_host_turns_resume_on_start_off_even_when_configuration_turns_it_on()
    {
        var builder = CliHost.CreateBuilder(c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gannet:Runs:ResumeOnStart"] = "true",
        }));
        using var host = builder.Build();

        Assert.False(host.Services.GetRequiredService<IOptions<GannetOptions>>().Value.Runs.ResumeOnStart);
    }

    [Fact]
    public void The_options_default_to_resuming_so_the_test_above_proves_the_override()
    {
        Assert.True(new GannetOptions().Runs.ResumeOnStart);
        var plain = new ServiceCollection().Configure<GannetOptions>(_ => { }).BuildServiceProvider();
        Assert.True(plain.GetRequiredService<IOptions<GannetOptions>>().Value.Runs.ResumeOnStart);
    }
}
