using Bunit;
using Bunit.TestDoubles;
using Gannet.Core.Domain;
using Gannet.Core.Storage;
using Gannet.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests.Ui;

public class HomePageTests : UiTestContext
{
    private static string QuestionOf(IRenderedComponent<Home> page) =>
        page.Find("textarea#question").GetAttribute("value") ?? page.Find("textarea#question").TextContent.Trim();

    [Fact]
    public void Pickers_are_filled_from_the_configured_services()
    {
        var page = Render<Home>();

        Assert.Contains("scripted", page.Find("select#main-model").InnerHtml, StringComparison.Ordinal);
        Assert.Contains("Same as main", page.Find("select#fast-model").InnerHtml, StringComparison.Ordinal);
        Assert.Contains("fake", page.Find("select#search").InnerHtml, StringComparison.Ordinal);
        Assert.True(page.Find("input#reader-builtin").HasAttribute("checked"));
    }

    [Fact]
    public void The_budget_fields_use_the_agreed_labels()
    {
        var page = Render<Home>();

        Assert.Equal("Searches per round", page.Find("label[for=max-searches]").TextContent.Trim());
        Assert.Equal("Pages in total", page.Find("label[for=max-pages]").TextContent.Trim());
        Assert.Empty(page.FindAll("#mode"));
    }

    [Fact]
    public void An_example_question_chip_fills_the_question_box_and_nothing_else()
    {
        var page = Render<Home>();
        page.Find("select#search").Change("fake");
        page.Find("input#reader-builtin").Change(false);
        page.Find("input#max-pages").Change("7");

        var chip = page.FindAll(".examples button.example")[1];
        chip.Click();

        Assert.Equal(chip.TextContent.Trim(), QuestionOf(page));
        Assert.Equal("fake", page.Find("select#search").GetAttribute("value"));
        Assert.False(page.Find("input#reader-builtin").HasAttribute("checked"));
        Assert.Equal("7", page.Find("input#max-pages").GetAttribute("value"));
        Assert.Empty(Runs.Started);
    }

    [Fact]
    public void The_example_chips_and_Clear_are_real_buttons_in_the_tab_order_that_never_submit()
    {
        var page = Render<Home>();

        var controls = page.FindAll(".examples button.example").Append(page.Find("button.clear")).ToList();
        Assert.Equal(4, controls.Count);
        Assert.All(controls, c =>
        {
            Assert.Equal("button", c.GetAttribute("type"));
            Assert.Null(c.GetAttribute("tabindex"));
            Assert.False(c.HasAttribute("disabled"));
        });
        Assert.Equal("Clear", page.Find("button.clear").TextContent.Trim());
    }

    [Fact]
    public void Clear_puts_the_whole_form_back_to_its_defaults()
    {
        var page = Render<Home>();
        var defaultPages = page.Find("input#max-pages").GetAttribute("value");
        page.Find("textarea#question").Change("How do gannets dive?");
        page.Find("input#max-pages").Change("7");
        page.Find("input#reader-builtin").Change(false);
        page.Find("textarea#question").Change("hi");
        page.Find("form").Submit();
        Assert.NotEmpty(page.FindAll("[role=alert]"));

        page.Find("button.clear").Click();

        Assert.Equal(string.Empty, QuestionOf(page));
        Assert.Equal(defaultPages, page.Find("input#max-pages").GetAttribute("value"));
        Assert.True(page.Find("input#reader-builtin").HasAttribute("checked"));
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.Empty(Runs.Started);
    }

    [Fact]
    public void Starting_builds_a_request_and_goes_to_the_run()
    {
        var page = Render<Home>();
        page.Find("textarea#question").Change("How do gannets dive?");
        page.Find("form").Submit();

        var request = Assert.Single(Runs.Started);
        Assert.Equal("How do gannets dive?", request.Question);
        Assert.Equal("dan", request.Owner);
        Assert.EndsWith("/runs/r_newrunnewrun", Services.GetRequiredService<BunitNavigationManager>().Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_question_shows_the_reason_and_starts_nothing()
    {
        var page = Render<Home>();
        page.Find("textarea#question").Change("hi");
        page.Find("form").Submit();

        Assert.Contains("3 to 2,000 characters", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(Runs.Started);
    }

    [Fact]
    public void A_question_asked_before_shows_the_link_to_that_run()
    {
        Runs.Previous = RunSummary.From(FakeRunService.Record("r_oldrunoldrun", RunStatus.Completed));
        var page = Render<Home>();
        page.Find("textarea#question").Change("How do gannets dive?");

        var notice = page.Find(".asked-before");
        Assert.Contains("You asked this on 19th October 2026. Open that run, or run it again below.", notice.TextContent, StringComparison.Ordinal);
        Assert.Equal("/runs/r_oldrunoldrun", notice.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void Starting_from_a_past_run_fills_its_question()
    {
        Runs.Runs["r_oldrunoldrun"] = FakeRunService.Record("r_oldrunoldrun", RunStatus.Completed, question: "Where do gannets nest?");
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo("/?from=r_oldrunoldrun");

        var page = Render<Home>();

        Assert.Equal("Where do gannets nest?", QuestionOf(page));
    }

    [Fact]
    public void Starting_from_another_owners_run_copies_nothing()
    {
        Runs.Runs["r_theirsrun1"] = FakeRunService.Record("r_theirsrun1", RunStatus.Completed, owner: "sam", question: "Secret question about gannets");
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo("/?from=r_theirsrun1");

        var page = Render<Home>();

        Assert.DoesNotContain("Secret question", page.Markup, StringComparison.Ordinal);
        Assert.Equal(string.Empty, QuestionOf(page));
    }

    [Fact]
    public void An_admin_can_start_from_another_owners_run()
    {
        Auth.SetAuthorized("root");
        Auth.SetRoles("admin");
        Runs.Runs["r_theirsrun1"] = FakeRunService.Record("r_theirsrun1", RunStatus.Completed, owner: "sam", question: "Where do gannets nest?");
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo("/?from=r_theirsrun1");

        var page = Render<Home>();

        Assert.Equal("Where do gannets nest?", QuestionOf(page));
    }

    [Fact]
    public async Task The_start_button_is_disabled_while_a_start_is_in_flight()
    {
        Runs.StartGate = new TaskCompletionSource();
        var page = Render<Home>();
        page.Find("textarea#question").Change("How do gannets dive?");

        page.Find("form").Submit();

        Assert.True(page.Find("button[type=submit]").HasAttribute("disabled"));
        Runs.StartGate.SetResult();
        await page.WaitForAssertionAsync(() => Assert.Single(Runs.Started));
    }

    [Fact]
    public void Readers_keep_the_configured_order_whatever_order_they_are_ticked_in()
    {
        Services.AddSingleton<Gannet.Core.Services.IServiceCatalog>(new TwoReaderCatalog(Catalog, World.Reader));
        var page = Render<Home>();

        page.Find("input#reader-jina").Change(true);
        page.Find("textarea#question").Change("How do gannets dive?");
        page.Find("form").Submit();

        Assert.Equal(["jina", "builtin"], Assert.Single(Runs.Started).Readers);
    }

    private sealed class TwoReaderCatalog(Gannet.Core.Services.IServiceCatalog inner, Gannet.Core.Services.IPageReader reader) : Gannet.Core.Services.IServiceCatalog
    {
        public IReadOnlyList<Gannet.Core.Services.ServiceDescriptor> SearchServices => inner.SearchServices;

        public IReadOnlyList<Gannet.Core.Services.ServiceDescriptor> Readers =>
            [inner.Readers[0] with { Name = "jina", DisplayName = "Jina" }, .. inner.Readers];

        public IReadOnlyList<Gannet.Core.Services.ModelDescriptor> Models => inner.Models;

        public Gannet.Core.Services.ISearchProvider GetSearch(string name) => inner.GetSearch(name);

        public Gannet.Core.Services.IPageReader GetReader(string name) => name == "jina" ? reader : inner.GetReader(name);

        public Task<Gannet.Core.Services.ServiceCheckResult> CheckAsync(string kind, string name, CancellationToken ct) => inner.CheckAsync(kind, name, ct);
    }

    [Fact]
    public void Recent_runs_lists_the_callers_five_newest_and_nobody_elses()
    {
        for (var day = 1; day <= 6; day++)
        {
            var id = $"r_recent{day:D6}";
            Runs.Runs[id] = FakeRunService.Record(id, RunStatus.Completed, question: $"Question {day}?") with
            {
                CreatedAt = new DateTimeOffset(2026, 10, day, 9, 0, 0, TimeSpan.Zero),
            };
        }

        Runs.Runs["r_theirs0000000"] = FakeRunService.Record("r_theirs0000000", RunStatus.Completed, owner: "someone-else", question: "Theirs?");

        var page = Render<Home>();

        var items = page.FindAll(".recent li");
        Assert.Equal(5, items.Count);
        Assert.NotNull(page.Find("a[href='/runs/r_recent000006']"));
        Assert.Empty(page.FindAll("a[href='/runs/r_recent000001']"));
        Assert.DoesNotContain("Theirs?", page.Markup, StringComparison.Ordinal);
        Assert.Contains("6th October 2026", items[0].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_admin_still_sees_only_their_own_recent_runs()
    {
        Auth.SetRoles("admin");
        Runs.Runs["r_theirs0000000"] = FakeRunService.Record("r_theirs0000000", RunStatus.Completed, owner: "someone-else", question: "Theirs?");
        var page = Render<Home>();
        Assert.Empty(page.FindAll(".recent"));
        Assert.DoesNotContain("Theirs?", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_runs_there_is_no_recent_list()
    {
        var page = Render<Home>();
        Assert.Empty(page.FindAll(".recent"));
    }
}
