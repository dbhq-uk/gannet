using System.Net;
using System.Net.Http.Headers;
using Gannet.Core.Domain;
using Gannet.Research.Runs;
using Gannet.Web.Tests.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace Gannet.Web.Tests.Ui;

/// <summary>The UI's own download link, with the REST API switched off.</summary>
public sealed class ExportEndpointTests : IDisposable
{
    private readonly GannetFactory factory = new(Settings());

    public void Dispose() => factory.Dispose();

    private static Dictionary<string, string?> Settings()
    {
        var settings = ApiKeyModeTests.Settings();
        settings["Gannet:Endpoints:Api"] = "false";
        return settings;
    }

    private HttpClient Client(string? key)
    {
        var client = factory.CreateClient();
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return client;
    }

    private async Task<string> FinishedRunAsync()
    {
        var runs = factory.Services.GetRequiredService<IRunService>();
        var started = await runs.StartAsync(new ResearchRequest { Question = "How do gannets dive?", Owner = "dan", MainModel = "scripted", Search = "fake" }, CancellationToken.None);
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        while (true)
        {
            var view = await runs.WaitAsync(started.Id, new Caller("dan", false), TimeSpan.FromSeconds(10), guard.Token);
            if (view!.Run.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled)
            {
                Assert.Equal(RunStatus.Completed, view.Run.Status);
                return started.Id;
            }
        }
    }

    [Theory]
    [InlineData("md", "text/markdown")]
    [InlineData("html", "text/html")]
    [InlineData("txt", "text/plain")]
    public async Task The_owner_downloads_the_report_in_three_formats_with_the_api_off(string format, string mediaType)
    {
        var id = await FinishedRunAsync();

        var response = await Client(ApiKeyModeTests.DanKey).GetAsync($"/runs/{id}/export?format={format}&download=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal($"gannet-{id}.{(format == "md" ? "md" : format)}", response.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(ApiKeyModeTests.DanKey).GetAsync("/api/runs")).StatusCode);
    }

    [Theory]
    [InlineData("md", false)]
    [InlineData("txt", false)]
    [InlineData("html", false)]
    [InlineData("md", true)]
    [InlineData("txt", true)]
    [InlineData("html", true)]
    public async Task Exports_forbid_content_sniffing(string format, bool download)
    {
        var id = await FinishedRunAsync();

        var response = await Client(ApiKeyModeTests.DanKey).GetAsync($"/runs/{id}/export?format={format}&download={download.ToString().ToLowerInvariant()}");

        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task Another_owners_run_is_a_404_exactly_like_a_missing_one()
    {
        var id = await FinishedRunAsync();

        var other = await Client(ApiKeyModeTests.OtherKey).GetAsync($"/runs/{id}/export");
        var missing = await Client(ApiKeyModeTests.OtherKey).GetAsync("/runs/r_doesnotexist/export");

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await other.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_unknown_format_is_a_400()
    {
        var id = await FinishedRunAsync();

        var response = await Client(ApiKeyModeTests.DanKey).GetAsync($"/runs/{id}/export?format=pdf");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_signed_out_visitor_cannot_download()
    {
        var id = await FinishedRunAsync();
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync($"/runs/{id}/export");

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_download_works_in_none_mode_on_this_machine()
    {
        using var none = new GannetFactory([]);
        var runs = none.Services.GetRequiredService<IRunService>();
        var started = await runs.StartAsync(new ResearchRequest { Question = "How do gannets dive?", Owner = "local", MainModel = "scripted", Search = "fake" }, CancellationToken.None);
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        while ((await runs.WaitAsync(started.Id, Caller.Local, TimeSpan.FromSeconds(10), guard.Token))!.Run.Status is not (RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled))
        {
        }

        var response = await none.CreateClient().GetAsync($"/runs/{started.Id}/export?format=md");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("## References", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
