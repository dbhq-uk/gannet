using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gannet.Web.Tests.Auth;

namespace Gannet.Web.Tests.Ui;

/// <summary>The first paint of the run page, as the real host sends it before any circuit connects.</summary>
public sealed class RunPagePrerenderTests : IDisposable
{
    private readonly GannetFactory factory = new(ApiKeyModeTests.Settings());

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task A_finished_runs_first_paint_shows_the_run_as_it_ran_and_never_says_no_searches_were_run()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKeyModeTests.DanKey);
        var created = await client.PostAsJsonAsync("/api/runs", new { question = "How do gannets dive?" });
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        while (JsonDocument.Parse(await client.GetStringAsync($"/api/runs/{id}?wait=10", guard.Token)).RootElement.GetProperty("status").GetString() is not ("completed" or "failed" or "cancelled"))
        {
        }

        var html = await client.GetStringAsync($"/runs/{id}", guard.Token);

        Assert.DoesNotContain("No searches were run", html, StringComparison.Ordinal);
        Assert.DoesNotContain("searches <b>0</b>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"srch", html, StringComparison.Ordinal);
    }
}
