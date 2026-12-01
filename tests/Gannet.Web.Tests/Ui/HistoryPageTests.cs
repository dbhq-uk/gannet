using Bunit;
using Gannet.Core.Domain;
using Gannet.Research.Runs;
using Gannet.Web.Components.Pages;

namespace Gannet.Web.Tests.Ui;

public class HistoryPageTests : UiTestContext
{
    public HistoryPageTests()
    {
        Runs.Runs["r_aaaaaaaaaaaa"] = FakeRunService.Record("r_aaaaaaaaaaaa", RunStatus.Completed, question: "How do gannets dive?");
        Runs.Runs["r_bbbbbbbbbbbb"] = FakeRunService.Record("r_bbbbbbbbbbbb", RunStatus.Failed, question: "Where do puffins nest?") with
        {
            CreatedAt = new DateTimeOffset(2026, 10, 21, 17, 5, 0, TimeSpan.Zero),
        };
        Runs.Runs["r_cccccccccccc"] = FakeRunService.Record("r_cccccccccccc", RunStatus.Completed, owner: "someone-else", question: "Theirs?");
    }

    [Fact]
    public void Lists_only_the_users_runs_with_links()
    {
        var page = Render<History>();
        var rows = page.FindAll(".runs-table tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.NotNull(page.Find("a[href='/runs/r_aaaaaaaaaaaa']"));
        Assert.NotNull(page.Find("a[href='/?from=r_aaaaaaaaaaaa']"));
        Assert.DoesNotContain("Theirs?", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Newest_first_with_a_long_date_and_the_status_in_words()
    {
        var page = Render<History>();
        var rows = page.FindAll(".runs-table tbody tr");
        Assert.Contains("Where do puffins nest?", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("21st October 2026", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("19th October 2026", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("failed", rows[0].QuerySelector(".run-status")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("completed", rows[1].QuerySelector(".run-status")!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Filtering_by_words_in_the_question()
    {
        var page = Render<History>();
        page.Find("input#filter").Input("puffin");
        Assert.Single(page.FindAll(".runs-table tbody tr"));
    }

    [Fact]
    public void A_filter_with_no_match_says_so()
    {
        var page = Render<History>();
        page.Find("input#filter").Input("walrus");
        Assert.Empty(page.FindAll(".runs-table"));
        Assert.Contains("No run matches", page.Find(".history-empty").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Delete_needs_a_second_click()
    {
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        Assert.Empty(Runs.Deleted);
        page.Find("button.confirm-delete[data-run='r_aaaaaaaaaaaa']").Click();
        Assert.Equal(["r_aaaaaaaaaaaa"], Runs.Deleted);
        Assert.Single(page.FindAll(".runs-table tbody tr"));
    }

    [Fact]
    public void Keep_backs_out_of_a_delete()
    {
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        page.Find("button.keep").Click();
        Assert.Empty(page.FindAll("button.confirm-delete"));
        Assert.NotNull(page.Find("button.delete[data-run='r_aaaaaaaaaaaa']"));
        Assert.Empty(Runs.Deleted);
    }

    [Fact]
    public void Only_one_row_asks_for_confirmation_at_a_time()
    {
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        page.Find("button.delete[data-run='r_bbbbbbbbbbbb']").Click();
        Assert.Single(page.FindAll("button.confirm-delete"));
        Assert.Equal("r_bbbbbbbbbbbb", page.Find("button.confirm-delete").GetAttribute("data-run"));
    }

    [Fact]
    public void A_run_that_is_gone_when_deleted_says_so_and_the_list_refreshes()
    {
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        Runs.Runs["r_aaaaaaaaaaaa"] = Runs.Runs["r_aaaaaaaaaaaa"] with { Owner = "someone-else" };
        page.Find("button.confirm-delete").Click();
        Assert.Empty(Runs.Deleted);
        Assert.Contains("is gone", page.Find("[role=status]").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".runs-table tbody tr"));
    }

    [Fact]
    public void After_a_delete_focus_goes_to_the_find_box()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        page.Find("button.confirm-delete").Click();
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    [Fact]
    public void After_the_first_delete_click_focus_goes_to_delete_for_good()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        Assert.Equal(FocusedReference(), page.Find("button.confirm-delete").GetAttribute("blazor:elementreference"));
    }

    [Fact]
    public void After_keep_focus_goes_back_to_that_rows_delete_button()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var page = Render<History>();
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        page.Find("button.keep").Click();
        Assert.Equal(FocusedReference(), page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").GetAttribute("blazor:elementreference"));
    }

    private string FocusedReference() =>
        ((Microsoft.AspNetCore.Components.ElementReference)JSInterop.Invocations.Last(i => i.Identifier == "Blazor._internal.domWrapper.focus").Arguments[0]!).Id;

    [Fact]
    public void An_admin_sees_the_owner_as_a_column_with_a_header()
    {
        Auth.SetAuthorized("dan");
        Auth.SetRoles("admin");
        var page = Render<History>();
        page.Find("input#everyone").Change(true);
        Assert.Contains(page.FindAll(".runs-table thead th"), th => th.TextContent.Trim() == "Owner");
        Assert.NotEmpty(page.FindAll(".runs-table tbody td.owner"));
        Assert.All(page.FindAll(".runs-table tbody tr"), row =>
        {
            Assert.Equal("Owner", row.QuerySelector("td.owner")!.GetAttribute("data-label"));
            Assert.Equal("Status", row.QuerySelector("td.st")!.GetAttribute("data-label"));
            Assert.Equal("Started", row.QuerySelector("td.when")!.GetAttribute("data-label"));
        });
    }

    [Fact]
    public void The_notice_region_exists_before_its_text_arrives()
    {
        var page = Render<History>();
        Assert.Empty(page.Find("[role='status']").TextContent.Trim());
        page.Find("button.delete[data-run='r_aaaaaaaaaaaa']").Click();
        Runs.Runs.Remove("r_aaaaaaaaaaaa");
        page.Find("button.confirm-delete").Click();
        Assert.Contains("gone", page.Find("[role='status']").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_table_keeps_its_roles_for_the_narrow_layout()
    {
        var page = Render<History>();
        Assert.Equal("table", page.Find(".runs-table").GetAttribute("role"));
        Assert.All(page.FindAll(".runs-table tbody tr"), r => Assert.Equal("row", r.GetAttribute("role")));
        Assert.All(page.FindAll(".runs-table tbody td"), c => Assert.Equal("cell", c.GetAttribute("role")));
    }

    [Fact]
    public void Owners_match_whatever_the_case()
    {
        Auth.SetAuthorized("DAN");
        var page = Render<History>();
        Assert.Equal(2, page.FindAll(".runs-table tbody tr").Count);
    }

    [Fact]
    public void A_normal_user_has_no_everyone_switch()
    {
        var page = Render<History>();
        Assert.Empty(page.FindAll("input#everyone"));
        Assert.DoesNotContain("Everyone's runs", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_admin_can_switch_to_everyones_runs_and_sees_the_owner()
    {
        Auth.SetAuthorized("dan");
        Auth.SetRoles("admin");
        var page = Render<History>();
        Assert.Equal(2, page.FindAll(".runs-table tbody tr").Count);
        Assert.Empty(page.FindAll(".runs-table .owner"));

        page.Find("input#everyone").Change(true);

        Assert.Equal(3, page.FindAll(".runs-table tbody tr").Count);
        Assert.Contains("someone-else", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_admin_can_delete_another_owners_run()
    {
        Auth.SetAuthorized("dan");
        Auth.SetRoles("admin");
        var page = Render<History>();
        page.Find("input#everyone").Change(true);
        page.Find("button.delete[data-run='r_cccccccccccc']").Click();
        page.Find("button.confirm-delete").Click();
        Assert.Equal(["r_cccccccccccc"], Runs.Deleted);
    }

    [Fact]
    public void With_no_runs_it_points_to_a_new_one()
    {
        Runs.Runs.Clear();
        var page = Render<History>();
        Assert.Contains("No runs yet", page.Find(".history-empty").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find(".history-empty a[href='/']"));
    }
}
