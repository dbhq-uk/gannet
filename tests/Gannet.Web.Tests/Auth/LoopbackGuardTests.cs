using Gannet.Web.Auth;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gannet.Web.Tests.Auth;

public class LoopbackGuardTests
{
    [Theory]
    [InlineData(new[] { "http://localhost:5080" }, true)]
    [InlineData(new[] { "http://127.0.0.1:5080", "http://[::1]:5080" }, true)]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "http://0.0.0.0:8080" }, false)]
    [InlineData(new[] { "http://+:8080" }, false)]
    [InlineData(new[] { "http://*:8080" }, false)]
    [InlineData(new[] { "http://[::]:8080" }, false)]
    [InlineData(new[] { "http://localhost:5080", "http://100.115.72.85:5080" }, false)]
    public void Only_loopback_addresses_pass(string[] addresses, bool expected)
    {
        Assert.Equal(expected, LoopbackGuard.IsLoopbackOnly(addresses));
    }

    [Theory]
    [InlineData(AuthMode.None, false, true)]
    [InlineData(AuthMode.None, true, false)]
    [InlineData(AuthMode.ApiKey, false, false)]
    [InlineData(AuthMode.Oidc, false, false)]
    public async Task The_host_stops_only_in_None_mode_without_the_override(AuthMode mode, bool allowNetwork, bool stops)
    {
        var lifetime = new FakeLifetime();
        var guard = new LoopbackGuard(
            new FakeServer("http://+:8080"),
            lifetime,
            new AuthOptions { Mode = mode, AllowUnauthenticatedNetwork = allowNetwork },
            NullLogger<LoopbackGuard>.Instance);

        await guard.StartAsync(CancellationToken.None);
        lifetime.Start();

        Assert.Equal(stops, lifetime.StopRequested);
        if (stops)
        {
            Environment.ExitCode = 0;
        }
    }

    private sealed class FakeServer(params string[] addresses) : IServer
    {
        public IFeatureCollection Features { get; } = Build(addresses);

        public void Dispose()
        {
        }

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
            where TContext : notnull => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private static FeatureCollection Build(string[] addresses)
        {
            var feature = new ServerAddressesFeature();
            foreach (var address in addresses)
            {
                feature.Addresses.Add(address);
            }

            var features = new FeatureCollection();
            features.Set<IServerAddressesFeature>(feature);
            return features;
        }
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource started = new();

        public CancellationToken ApplicationStarted => started.Token;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public bool StopRequested { get; private set; }

        public void Start() => started.Cancel();

        public void StopApplication() => StopRequested = true;
    }

    private sealed class ServerAddressesFeature : IServerAddressesFeature
    {
        public ICollection<string> Addresses { get; } = [];

        public bool PreferHostingUrls { get; set; }
    }
}
