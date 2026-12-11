using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.Manifests;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Presence;
using Lapis.Launcher.Custom.Bridges;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Drivers.Discord;
using Lapis.Launcher.Drivers.Extensions;
using Lapis.Launcher.Drivers.Gbe;
using Lapis.Launcher.Drivers.P2P;
using Lapis.SDK;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Drivers;

/// <summary>Social settings: Discord Rich Presence on or off, its application id and how much it shows (<c>social:settings</c> in records.db).</summary>
public sealed class LapisSocialSettings(LapisStore store) : IPresencePrivacySource
{
    private const string Key = "social:settings";

    public sealed record Values(bool DiscordEnabled = true, string DiscordClientId = "", PresencePrivacy Privacy = PresencePrivacy.GameNameOnly);

    public event Action? Changed;

    public Values Current
    {
        get
        {
            try
            {
                return store.Get(Key) is { } json ? JsonSerializer.Deserialize<Values>(json, Options) ?? new Values() : new Values();
            }
            catch (JsonException)
            {
                return new Values();
            }
        }
    }

    public void Save(Values values)
    {
        store.Set(Key, JsonSerializer.Serialize(values, Options));
        Changed?.Invoke();
    }

    public PresencePrivacy For(string sinkKey) => Current.DiscordEnabled ? Current.Privacy : PresencePrivacy.Off;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
}

/// <summary>Follows launches: shows a game's presence on every sink (Discord) and clears it when the game exits or crashes; the game's own Rich Presence (Lapis GBE) is forwarded.</summary>
public sealed class LapisPresenceCoordinator(IServiceProvider services)
{
    private readonly System.Collections.Generic.List<IDisposable> _subscriptions = [];

    public void Start()
    {
        if (services.GetService<IPluginEventBus>() is not { } bus || services.GetService<PresenceBroadcaster>() is not { } presence)
            return;

        var catalog = services.GetService<ICatalogService>();

        _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>(async (e, ct) =>
        {
            var game = catalog == null ? null : await catalog.GetAsync(e.GameId, ct);
            await presence.GameStartedAsync(new PresenceState(e.GameId, game?.Title ?? "a game", DateTime.UtcNow), ct);
        }));

        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, ct) => presence.GameExitedAsync(e.GameId, ct)));

        if (services.GetService<LiveSessionStore>() is { } live)
            live.Changed += id =>
            {
                var snapshot = live.Get(id);
                _ = snapshot == null ? Task.CompletedTask : presence.ApplyGamePresenceAsync(id, snapshot.StatusText, null, null, null, clear: snapshot.StatusText == null);
            };
    }
}

public static class LapisDriverServices
{
    /// <summary>
    /// Every driver, in one place: Lapis GBE (overlay), Depot (acquisition + manifests), Steam (Discover), P2P
    /// (swarm acquisition, peer save sync, shares, co-op), Discord (presence) and the extension catalog. Drivers
    /// depend on Core only; the launcher supplies where their data lives and what they read.
    /// </summary>
    public static IServiceCollection AddLapisDrivers(this IServiceCollection services)
    {
        // Lapis GBE: its files live in the Lapis data folder (Overlays/lapis-gbe/); without them it's not configured
        services.AddSingleton<IGbeBinarySource>(_ => new FolderGbeBinarySource(() => AppPaths.GetConfigPath("Overlays", "lapis-gbe")));
        services.AddSingleton<LapisGbeOverlayProvider>();
        services.AddSingleton<IOverlayProvider>(sp => sp.GetRequiredService<LapisGbeOverlayProvider>());

        // Depot: the player's external tools, and packaged games' manifests
        services.AddSingleton<IExternalToolSource>(sp => sp.GetRequiredService<Sources.ExternalToolStore>());
        services.AddLapisDepotDriver();
        services.AddSingleton<IManifestSourceProvider>(sp => new LapisManifestFileSource(async (key, ct) =>
            (await sp.GetRequiredService<ICatalogService>().ResolveAsync(key, ct))?.Install?.Directory));

        // Steam: Discover
        services.AddLapisSteamDriver();

        // P2P: the sidecar lives in its own profile under the Lapis data folder
        services.AddSingleton(sp => new P2POptions
        {
            HomeDirectory = AppPaths.GetConfigPath("P2P", "node"),
            DeviceName = sp.GetService<LapisDevice>()?.Name,
        });
        services.AddSingleton(_ => new P2PServiceOptions { ViewsDirectory = AppPaths.GetConfigPath("P2P", "views") });
        services.AddSingleton(sp => new P2PSaveSyncOptions
        {
            Root = AppPaths.GetConfigPath("SaveBackups", "P2P"),
            DeviceId = sp.GetService<LapisDevice>()?.DeviceId.ToString("N") ?? "",
        });
        services.AddLapisP2PDriver();

        // Discord: presence, under the player's privacy mode
        services.AddSingleton<LapisSocialSettings>();
        services.AddSingleton<IPresencePrivacySource>(sp => sp.GetRequiredService<LapisSocialSettings>());
        services.AddSingleton(sp => new DiscordOptions { ClientId = sp.GetRequiredService<LapisSocialSettings>().Current.DiscordClientId });
        services.AddLapisDiscordDriver();
        services.AddSingleton<PresenceBroadcaster>();
        services.AddSingleton<LapisPresenceCoordinator>();

        // Extensions: installed packages and approvals live in records.db; packages come from a folder, the server and peers
        services.AddSingleton(_ => new ExtensionsOptions { Root = AppPaths.GetConfigPath("Extensions") });
        services.AddSingleton<IExtensionSource>(sp => new FolderExtensionSource("local-folder", "A folder on this computer", () => AppPaths.GetConfigPath("Extensions", "Local")));
        services.AddSingleton<IExtensionSource>(sp => new ServerExtensionSource(() =>
        {
            if (ServerProfileService.ActiveAddressOf(sp) is not { } address)
                return null;

            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient();
            client.BaseAddress = address;
            return client;
        }));
        services.AddSingleton<IExtensionSource>(sp => new P2PExtensionSource(
            sp.GetRequiredService<P2PDaemon>(), sp.GetRequiredService<P2PService>(), AppPaths.GetConfigPath("P2P", "extensions")));
        services.AddLapisExtensionsDriver();

        return services;
    }

    /// <summary>Starts what runs in the background: the P2P sidecar (if it's installed), presence, and the extensions the player had enabled.</summary>
    public static void StartLapisDrivers(IServiceProvider services)
    {
        var log = services.GetService<ILoggerFactory>()?.CreateLogger("Lapis.Drivers");

        try
        {
            services.GetRequiredService<LapisPresenceCoordinator>().Start();
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "[Presence] Presence couldn't start");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (services.GetRequiredService<P2POptions>().AutoStart)
                    await services.GetRequiredService<P2PDaemon>().StartAsync();

                await services.GetRequiredService<ExtensionManager>().ActivateEnabledAsync();
            }
            catch (Exception ex)
            {
                log?.LogWarning(ex, "[Drivers] A driver couldn't start");
            }
        });
    }
}
