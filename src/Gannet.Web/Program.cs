using Gannet.Core;
using Gannet.Core.Json;
using Gannet.Providers;
using Gannet.Research;
using Gannet.Research.Mcp;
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
builder.Services.AddScoped<CurrentCaller>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOpenApi();
if (endpoints.Mcp)
{
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<IMcpTransport>(sp => new HttpMcpTransport(sp.GetRequiredService<IHttpContextAccessor>(), endpoints.Ui));
    builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<GannetMcpTools>(GannetJson.CreateOptions());
}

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

if (endpoints.Mcp)
{
    app.MapMcp("/mcp").RequireAuthorization();
}

if (endpoints.Ui)
{
    // Style sheets, scripts, fonts and images hold no data, and the sign-in page needs them before anyone is signed in.
    app.MapStaticAssets().AllowAnonymous();
    app.MapUiEndpoints();
    app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
}

app.Run();

/// <summary>Entry point, public so WebApplicationFactory can find it.</summary>
public partial class Program;
