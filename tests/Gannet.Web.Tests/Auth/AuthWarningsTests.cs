using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Gannet.Web.Tests.Auth;

public sealed class AuthWarningsTests
{
    private static async Task<List<string>> WarningsAsync(Dictionary<string, string?> settings)
    {
        var logs = new CapturedLogs();
        using var factory = new GannetFactory(settings);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddLogging(l => l.AddProvider(logs))));
        using var client = host.CreateClient();
        await client.GetAsync("/healthz");
        return [.. logs.Warnings];
    }

    private static Dictionary<string, string?> Oidc() => new()
    {
        ["Gannet:Auth:Mode"] = "Oidc",
        ["Gannet:Auth:Oidc:Authority"] = "https://id.example",
        ["Gannet:Auth:Oidc:ClientId"] = "gannet",
    };

    [Fact]
    public async Task Oidc_with_no_keys_warns_that_the_api_mcp_and_server_mode_have_no_way_in()
    {
        var warning = Assert.Single(await WarningsAsync(Oidc()), w => w.Contains("ApiKeys is empty", StringComparison.Ordinal));
        Assert.Contains("API, MCP and gannet --server", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oidc_with_a_key_does_not_warn()
    {
        var settings = Oidc();
        settings["Gannet:Auth:ApiKeys:0:Name"] = "dan";
        settings["Gannet:Auth:ApiKeys:0:Sha256"] = Gannet.Core.Security.ApiKeys.Hash(ApiKeyModeTests.DanKey);
        Assert.DoesNotContain(await WarningsAsync(settings), w => w.Contains("ApiKeys is empty", StringComparison.Ordinal));
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly List<string> warnings = [];

        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (warnings)
                {
                    return [.. warnings];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Capture(this);

        public void Dispose()
        {
        }

        private sealed class Capture(CapturedLogs owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                {
                    lock (owner.warnings)
                    {
                        owner.warnings.Add(formatter(state, exception));
                    }
                }
            }
        }
    }
}
