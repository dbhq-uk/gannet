namespace Gannet.Web.Auth;

/// <summary>Says at start what the chosen sign-in settings leave without a way in.</summary>
public sealed partial class AuthWarnings(AuthOptions auth, ILogger<AuthWarnings> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (auth.Mode == AuthMode.Oidc && auth.ApiKeys.Count == 0)
        {
            LogNoKeys(log);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Oidc sign-in is on and Gannet:Auth:ApiKeys is empty. Browsers can sign in, but the API, MCP and gannet --server have no way in, because they use API keys. Make one with: gannet keys new <name>")]
    private static partial void LogNoKeys(ILogger logger);
}
