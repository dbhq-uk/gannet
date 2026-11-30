using Gannet.Core;
using Gannet.Providers;
using Gannet.Research;
using Gannet.Web;
using Gannet.Web.Api;
using Gannet.Web.Auth;
using Gannet.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("gannet.json", optional: true);

builder.Services.AddGannetCore(builder.Configuration);
builder.Services.AddGannetProviders(builder.Configuration);
builder.Services.AddGannetResearch(builder.Configuration);
builder.AddGannetAuthentication();

var endpoints = builder.Configuration.GetSection("Gannet:Endpoints").Get<EndpointOptions>() ?? new EndpointOptions();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddOpenApi();

var app = builder.Build();
app.UseWebSockets();
app.UseGannetLoopbackGuard();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapHostingCheck();                 // /healthz (anonymous)
app.MapSignOut();

if (endpoints.Api)
{
    app.MapGannetApi(endpoints);
    app.MapOpenApi().RequireAuthorization();
}

if (endpoints.Ui)
{
    app.MapStaticAssets();
    app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
}

app.Run();

/// <summary>Entry point, public so WebApplicationFactory can find it.</summary>
public partial class Program;
