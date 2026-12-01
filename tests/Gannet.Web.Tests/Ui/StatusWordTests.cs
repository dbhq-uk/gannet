using Bunit;
using Gannet.Core.Domain;
using Gannet.Web.Components.Pages;

namespace Gannet.Web.Tests.Ui;

public class StatusWordTests : UiTestContext
{
    private const string Id = "r_abcdefghijkm";

    public static TheoryData<RunStatus, string> Words => new()
    {
        { RunStatus.Queued, "queued" },
        { RunStatus.Running, "running" },
        { RunStatus.Completed, "completed" },
        { RunStatus.Failed, "failed" },
        { RunStatus.Cancelled, "cancelled" },
        { RunStatus.Interrupted, "interrupted" },
    };

    [Theory]
    [MemberData(nameof(Words))]
    public void The_run_page_history_and_recent_runs_show_the_same_word(RunStatus status, string word)
    {
        Runs.Runs[Id] = FakeRunService.Record(Id, status);

        var runPage = Render<RunPage>(p => p.Add(x => x.Id, Id)).Find(".run-header .status").TextContent;
        var history = Render<History>().Find(".runs-table .run-status").TextContent;
        var home = Render<Home>().Find(".recent .s").TextContent;

        Assert.StartsWith(word, runPage.Trim(), StringComparison.Ordinal);
        Assert.Equal(word, history.Trim());
        Assert.Equal(word, home.Trim());
    }
}
