using Bunit;
using Gannet.Core.Services;
using Gannet.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;
using ServiceDescriptor = Gannet.Core.Services.ServiceDescriptor;

namespace Gannet.Web.Tests.Ui;

public class ServicesPageTests : UiTestContext
{
    public ServicesPageTests() => Auth.SetRoles("admin");

    [Fact]
    public void A_signed_in_user_who_is_not_an_admin_sees_the_listing_but_no_check_buttons()
    {
        Auth.SetRoles();
        var page = Render<Services>();

        Assert.Empty(page.FindAll("button.check"));
        Assert.Empty(page.FindAll("th:contains('Check')"));
        Assert.Contains("Checks are for admins", page.Markup, StringComparison.Ordinal);
        Assert.Contains("scripted", page.Find("table.models").TextContent, StringComparison.Ordinal);
        Assert.Contains("builtin", page.Find("table.readers").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_admin_sees_a_check_button_on_every_row_and_no_admins_only_line()
    {
        var page = Render<Services>();

        Assert.Equal(3, page.FindAll("button.check").Count);
        Assert.DoesNotContain("Checks are for admins", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_is_not_run_for_a_user_who_is_not_an_admin()
    {
        Auth.SetRoles();
        var calls = 0;
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, _ =>
        {
            calls++;
            return Task.FromResult(new ServiceCheckResult(true, "ok"));
        }));
        var page = Render<Services>();

        Assert.Empty(page.FindAll("button.check"));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Shows_models_search_services_and_readers_with_terms()
    {
        var page = Render<Services>();
        Assert.Contains("scripted", page.Find("table.models").TextContent, StringComparison.Ordinal);
        Assert.Contains("fake", page.Find("table.search").TextContent, StringComparison.Ordinal);
        Assert.Contains("builtin", page.Find("table.readers").TextContent, StringComparison.Ordinal);
        Assert.Contains(Catalog.SearchServices[0].Terms.Note, page.Find("table.search").TextContent, StringComparison.Ordinal);
        Assert.Contains(Catalog.Readers[0].Terms.Note, page.Find("table.readers").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_whether_results_may_be_stored()
    {
        var page = Render<Services>();
        var search = Catalog.SearchServices[0].Terms.MayPersistResults ? "May be stored" : "Not stored";
        Assert.Contains(search, page.Find("table.search tbody tr .stored").TextContent, StringComparison.Ordinal);
        var reader = Catalog.Readers[0].Terms.MayPersistResults ? "May be stored" : "Not stored";
        Assert.Contains(reader, page.Find("table.readers tbody tr .stored").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_shows_the_result_in_the_row()
    {
        var page = Render<Services>();
        page.Find("table.search button.check").Click();
        page.WaitForAssertion(() => Assert.Contains("ok", page.Find("table.search .check-result").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.Find("table.readers .check-result").TextContent);
        Assert.NotNull(page.Find("table.search .check-result.ok"));
    }

    [Fact]
    public void A_failed_check_shows_in_the_row_as_a_problem()
    {
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, _ => Task.FromResult(new ServiceCheckResult(false, "Could not connect (ConnectionError)."))));
        var page = Render<Services>();
        page.Find("table.models button.check").Click();
        page.WaitForAssertion(() => Assert.Contains("Problem: Could not connect", page.Find("table.models .check-result.bad").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_check_that_throws_says_it_failed_without_the_exception_text()
    {
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, _ => throw new InvalidOperationException("secret-token-123")));
        var page = Render<Services>();
        page.Find("table.readers button.check").Click();
        page.WaitForAssertion(() => Assert.Contains("failed", page.Find("table.readers .check-result.bad").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("secret-token-123", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_rejects_its_argument_shows_gannets_own_words()
    {
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, _ => throw new ArgumentException("Unknown kind 'x'.", "kind")));
        var page = Render<Services>();
        page.Find("table.search button.check").Click();
        var text = page.Find("table.search .check-result.bad").TextContent;
        Assert.Contains("Unknown kind 'x'.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_checked_row_is_checked()
    {
        var asked = new List<(string Kind, string Name)>();
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, call =>
        {
            asked.Add(call);
            return Task.FromResult(new ServiceCheckResult(true, "fine"));
        }));
        var page = Render<Services>();
        page.Find("table.readers button.check").Click();
        page.WaitForAssertion(() => Assert.Single(asked));
        Assert.Equal(("reader", "builtin"), asked[0]);
    }

    [Fact]
    public void A_check_uses_a_token_that_is_cancelled_when_the_page_goes()
    {
        var tokens = new List<CancellationToken>();
        Services.AddSingleton<IServiceCatalog>(new ScriptedCheckCatalog(Catalog, _ => Task.FromResult(new ServiceCheckResult(true, "fine")), tokens.Add));
        var page = Render<Services>();
        page.Find("table.readers button.check").Click();
        page.WaitForAssertion(() => Assert.Single(tokens));
        Assert.True(tokens[0].CanBeCanceled);
        Assert.False(tokens[0].IsCancellationRequested);
        Renderer.DisposeComponents();
        Assert.True(tokens[0].IsCancellationRequested);
    }

    [Fact]
    public void The_status_region_is_in_the_page_before_the_check_and_still_there_after_it()
    {
        var page = Render<Services>();
        var before = page.Find("table.search .check-result");
        Assert.Equal("status", before.GetAttribute("role"));
        Assert.Empty(before.TextContent);

        page.Find("table.search button.check").Click();
        page.WaitForAssertion(() => Assert.Contains("OK", page.Find("table.search .check-result").TextContent, StringComparison.Ordinal));

        Assert.Equal("status", page.Find("table.search .check-result").GetAttribute("role"));
        Assert.Equal(page.FindAll("table.search tbody tr").Count, page.FindAll("table.search .check-result").Count);
    }

    [Fact]
    public void Each_check_button_names_its_row_for_a_screen_reader()
    {
        var page = Render<Services>();
        Assert.Equal("Check search service fake", page.Find("table.search button.check").GetAttribute("aria-label"));
    }

    private sealed class ScriptedCheckCatalog(IServiceCatalog inner, Func<(string Kind, string Name), Task<ServiceCheckResult>> check, Action<CancellationToken>? sawToken = null) : IServiceCatalog
    {
        public IReadOnlyList<ServiceDescriptor> SearchServices => inner.SearchServices;

        public IReadOnlyList<ServiceDescriptor> Readers => inner.Readers;

        public IReadOnlyList<ModelDescriptor> Models => inner.Models;

        public ISearchProvider GetSearch(string name) => inner.GetSearch(name);

        public IPageReader GetReader(string name) => inner.GetReader(name);

        public Task<ServiceCheckResult> CheckAsync(string kind, string name, CancellationToken ct)
        {
            sawToken?.Invoke(ct);
            return check((kind, name));
        }
    }
}
