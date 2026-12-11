using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Extensions;
using Lapis.SDK;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Extensions;
using Lapis.SDK.Factories;
using Lapis.SDK.Providers;
using Lapis.SDK.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.IntegrationTests.Tests;

/// <summary>
/// The launcher's service graph as <c>App.ConfigureServices</c> builds it, Lapis's registrations included
/// (<c>AddCustomClient</c>): it runs with no server configured, and each server profile's proxy headers reach
/// that server, and only it, on the SDK's ping, API requests and SignalR hub connection.
/// </summary>
[Collection(nameof(AppPathsCollection))]
public sealed class ServerOptionalLauncherTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-it-" + Guid.NewGuid().ToString("N"));

    public ServerOptionalLauncherTests()
    {
        AppPaths.UseConfigDirectory(Path.Combine(_folder, "Data"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task With_no_server_the_library_fills_from_this_computer_without_a_network_request()
    {
        var installs = Path.Combine(_folder, "Games");
        var game = Directory.CreateDirectory(Path.Combine(installs, "Packed Game")).FullName;
        File.WriteAllText(Path.Combine(game, "lapis_manifest.json"), """{ "title": "Packed Game", "executables": [] }""");
        File.WriteAllText(Path.Combine(game, "game.exe"), "MZ");

        var network = new CountingHandler();
        await using var services = BuildLauncher(s =>
        {
            s.AddOptions<Settings.Settings>().Configure(o => o.Games.InstallDirectories = [installs]);
            s.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => network));
        });

        services.GetRequiredService<ServerProfileService>().Start();
        services.GetRequiredService<IConnectionClient>().HasServerAddress().ShouldBeFalse();
        ServerProfileService.ActiveAddressOf(services).ShouldBeNull();

        var coordinator = services.GetRequiredService<LibrarySyncCoordinator>();
        await coordinator.SyncNowAsync(LibrarySyncReason.Startup);

        var server = coordinator.Providers.OfType<LapisServerProvider>().Single();
        server.State.ShouldBe(LibraryProviderState.Unavailable);

        // The library reads records.db through the same service the library page uses
        await using var scope = services.CreateAsyncScope();
        var items = await scope.ServiceProvider.GetRequiredService<Lapis.Launcher.Services.LibraryService>().GetItemsAsync();
        var item = items.ShouldHaveSingleItem();
        item.Name.ShouldBe("Packed Game");
        item.State.ShouldBe(Lapis.Launcher.Models.ListItemState.Installed);

        File.Exists(AppPaths.GetConfigPath("records.db")).ShouldBeTrue();
        network.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Proxy_headers_reach_their_own_server_on_ping_api_and_hub_and_no_other_host()
    {
        await using var server = await StandInServer.StartAsync();
        var byIp = new Uri($"http://127.0.0.1:{server.Port}/");
        var byName = new Uri($"http://localhost:{server.Port}/");

        await using var services = BuildLauncher(s =>
            s.AddOptions<Settings.Settings>().Configure(o => o.Authentication.ServerAddress = byIp));

        var profiles = services.GetRequiredService<ServerProfileService>();
        var active = profiles.Add(byIp, "Proxied", [new ServerProxyHeader("X-Pangolin-Access-Token", "tunnel-secret", IsSecret: true)]);
        profiles.Add(byName, "Same box by name", [new ServerProxyHeader("X-Other-Token", "other", IsSecret: false)]);
        await profiles.ActivateAsync(active.Id);

        // Ping (ConnectionClient's own HttpClient)
        (await services.GetRequiredService<IConnectionClient>().PingAsync(byIp)).ShouldBeTrue();

        // An API request through the SDK's request factory (IHttpClientFactory)
        await services.GetRequiredService<ApiRequestFactory>().Create().UseRoute("/api/Echo").GetAsync<string>();

        // A SignalR hub connection (the RPC hub, outside IHttpClientFactory)
        services.GetRequiredService<ISettingsProvider>().Update(s => s.Authentication.Token = new SDK.Models.AuthToken { AccessToken = "token" });
        var rpc = services.GetRequiredService<RpcClient>();
        await rpc.ConnectAsync(byIp);
        rpc.IsConnected.ShouldBeTrue();
        await rpc.DisconnectAsync();

        // A request to the same box under another host name carries that profile's headers instead
        var factory = services.GetRequiredService<IHttpClientFactory>();
        (await factory.CreateClient().GetAsync(new Uri(byName, "api/Echo"))).IsSuccessStatusCode.ShouldBeTrue();

        // ...and one to a host with no profile carries none
        (await factory.CreateClient().GetAsync(new Uri($"http://[::1]:{server.Port}/api/Echo"))).IsSuccessStatusCode.ShouldBeTrue();

        var toIp = server.Requests.Where(r => r.Host == "127.0.0.1").ToList();
        toIp.ShouldContain(r => r.Method == "HEAD" && r.Path == "/");
        toIp.ShouldContain(r => r.Path == "/api/Echo");
        toIp.ShouldContain(r => r.Path.StartsWith("/rpc"));
        toIp.ShouldAllBe(r => r.Headers.GetValueOrDefault("X-Pangolin-Access-Token") == "tunnel-secret");
        toIp.ShouldAllBe(r => !r.Headers.ContainsKey("X-Other-Token"));

        var toName = server.Requests.Where(r => r.Host == "localhost").ToList();
        toName.ShouldNotBeEmpty();
        toName.ShouldAllBe(r => r.Headers.GetValueOrDefault("X-Other-Token") == "other" && !r.Headers.ContainsKey("X-Pangolin-Access-Token"));

        var toOther = server.Requests.Where(r => r.Host == "[::1]").ToList();
        toOther.ShouldNotBeEmpty();
        toOther.ShouldAllBe(r => !r.Headers.ContainsKey("X-Pangolin-Access-Token") && !r.Headers.ContainsKey("X-Other-Token"));
    }

    /// <summary>
    /// With the real registrations, records.db in the data folder is the launcher's only database (the key/value
    /// store included), and every service Lapis registers resolves.
    /// </summary>
    [Fact]
    public async Task Every_Lapis_service_resolves_on_records_db_alone()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddOptions<Settings.Settings>().Configure(_ => { });
        services.AddSingleton<IServerConfigurationRefresher, NoopRefresher>();
        services.AddLANCommanderClient<Settings.Settings>();
        services.AddLANCommanderLauncher();

        var before = services.ToHashSet();
        services.AddCustomClient();
        var lapis = services.Where(d => !before.Contains(d) && !d.ServiceType.ContainsGenericParameters).ToList();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var records = scope.ServiceProvider.GetRequiredService<GameRecordStore>();
        records.DatabasePath.ShouldBe(Path.Combine(_folder, "Data", LapisRecordsContext.FileName));
        scope.ServiceProvider.GetRequiredService<LapisStore>().Path.ShouldBe(records.DatabasePath);

        var failures = new List<string>();

        foreach (var descriptor in lapis)
        {
            try
            {
                scope.ServiceProvider.GetServices(descriptor.ServiceType).ShouldNotBeNull();
            }
            catch (Exception ex)
            {
                failures.Add($"{descriptor.ServiceType.Name} ({descriptor.ImplementationType?.Name ?? "factory"}): {ex.GetBaseException().Message}");
            }
        }

        failures.ShouldBeEmpty();

        // The Phase 3 drivers are all there, under their keys
        scope.ServiceProvider.GetServices<Lapis.Launcher.Core.Presence.IPresenceSink>().Select(s => s.Key).ShouldContain("discord");
        scope.ServiceProvider.GetServices<Lapis.Launcher.Core.Discover.IDiscoverProvider>().Select(s => s.Key).ShouldContain("steam");
        scope.ServiceProvider.GetServices<Lapis.Launcher.Core.Acquisition.IAcquisitionDriver>().Select(s => s.Key).ShouldContain("depot");
        scope.ServiceProvider.GetServices<Lapis.Launcher.Core.Acquisition.IAcquisitionDriver>().Select(s => s.Key).ShouldContain("p2p");
        scope.ServiceProvider.GetRequiredService<Lapis.Launcher.Core.P2P.IP2PService>().ShouldNotBeNull();
        scope.ServiceProvider.GetRequiredService<Lapis.Launcher.Core.Extensions.ExtensionManager>().ShouldNotBeNull();
        scope.ServiceProvider.GetRequiredService<Lapis.Launcher.Features.GameDetail.IGameActions>().ShouldNotBeNull();
    }

    /// <summary>The launcher's registrations as <c>App.ConfigureServices</c> makes them (records.db in the test's data folder).</summary>
    private static ServiceProvider BuildLauncher(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddHttpClient();
        services.AddOptions<Settings.Settings>().Configure(_ => { });
        services.AddSingleton<IServerConfigurationRefresher, NoopRefresher>();
        services.AddLANCommanderClient<Settings.Settings>();
        services.AddLANCommanderLauncher();
        services.AddCustomClient();

        configure(services);
        return services.BuildServiceProvider();
    }

    private sealed class NoopRefresher : IServerConfigurationRefresher
    {
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private int _count;

        public int Count => _count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    /// <summary>
    /// A stand-in server on a free loopback port (bound through <c>localhost</c>, so 127.0.0.1, [::1] and localhost
    /// all reach it with their own Host header): answers the SDK's ping, an echo route and a SignalR hub at
    /// <c>/rpc</c>, recording every request's host and headers.
    /// </summary>
    private sealed class StandInServer : IAsyncDisposable
    {
        private WebApplication _app = null!;

        public int Port { get; private set; }

        public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

        public static async Task<StandInServer> StartAsync()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var self = new StandInServer { Port = port };
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://localhost:{port}");
            builder.Services.AddSignalR();

            var app = builder.Build();

            app.Use(async (context, next) =>
            {
                self.Requests.Enqueue(new RecordedRequest(
                    context.Request.Host.Host,
                    context.Request.Method,
                    context.Request.Path.Value ?? "",
                    context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));

                if (context.Request.Headers.TryGetValue("X-Ping", out var ping))
                {
                    context.Response.Headers["X-Pong"] = new string(ping.ToString().Reverse().ToArray());
                    context.Response.StatusCode = 200;
                    return;
                }

                await next();
            });

            app.MapGet("/api/Echo", () => Results.Json("ok"));
            app.MapHub<EmptyHub>("/rpc");

            self._app = app;
            await app.StartAsync();
            return self;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class EmptyHub : Hub;

    private sealed record RecordedRequest(string Host, string Method, string Path, Dictionary<string, string> Headers);
}

[CollectionDefinition(nameof(AppPathsCollection), DisableParallelization = true)]
public sealed class AppPathsCollection;
