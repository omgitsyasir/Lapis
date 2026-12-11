using Lapis.Launcher.Core.Saves;
using System;
using System.Linq;
using Lapis.Custom.Contracts.Bridges;
using Lapis.Launcher.Custom.Achievements;
using Lapis.Launcher.Custom.Bridges;
using Lapis.Launcher.Custom.Bridges.Transports;
using Lapis.Launcher.Custom.CloudSync;
using Lapis.Launcher.Custom.Compatibility;
using Lapis.Launcher.Custom.Developer;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Custom.Diagnostics;
using Lapis.Launcher.Custom.GameInfo;
using Lapis.Launcher.Custom.Identity;
using Lapis.Launcher.Custom.Integrations;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Overlay;
using Lapis.Launcher.Custom.Overlay.Input;
using Lapis.Launcher.Custom.Saves;
using Lapis.Launcher.Custom.Saves.Sync;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Custom.Transfers;
using Lapis.Launcher.Plugins;
using Lapis.Launcher.Plugins.Extensions;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Custom.TreeHash;
using Lapis.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom;

/// <summary>
/// The fork's single registration entry point, called from <c>App.ConfigureServices</c>
/// before <c>AddLauncherPlugins()</c>.
/// </summary>
public static class CustomServices
{
    public static IServiceCollection AddCustomClient(this IServiceCollection services)
    {
        // Developer Options: the setting, the verbose trace, and the in-memory log its viewer shows,
        // fed by a logger provider beside the file and console ones
        services.AddSingleton<LapisDeveloperOptions>();
        services.AddSingleton<LapisDevTrace>();
        services.AddSingleton<LapisDevLog>();
        services.AddSingleton<ILoggerProvider, DevLogProvider>();
        services.AddSingleton<ISettingsPageExtension, DeveloperOptionsSettingsExtension>();
        services.AddSingleton<IContextMenuExtension, DeveloperMenuExtension>();

        // Cloud save status: the tracker follows launches through plugin events, and the handler
        // watches every /api/Saves/ request for the transfer results the SDK only logs.
        services.AddSingleton<CloudSyncTracker>();
        services.AddTransient<SaveTransferObserverHandler>();
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<SaveTransferObserverHandler>());

        // Saves: which cloud save is on this computer, each upload's parent (and rollbacks), and the Manage
        // dialog's Saves section, which takes the place of upstream's
        services.AddSingleton<SaveLineage>();
        services.AddTransient<SaveLineageHandler>();
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<SaveLineageHandler>());
        services.AddSingleton<CloudSavesManageSection>();
        services.AddSingleton<IGameManageSectionExtension>(sp => sp.GetRequiredService<CloudSavesManageSection>());

        // Lapis server features: capability negotiation, and the local store that caches what they return
        // records.db is the launcher's only database (AddLANCommanderLauncher registers it); the key/value store
        // lives in its Lapis_* tables, which its migrations create
        if (services.All(d => d.ServiceType != typeof(GameRecordStore)))
            services.AddLapisRecords();

        services.AddSingleton<LapisStore>(sp =>
        {
            var records = sp.GetRequiredService<GameRecordStore>();
            return new LapisStore(records.DatabasePath, records.EnsureMigrated, sp.GetService<ILogger<LapisStore>>());
        });

        // The active server for records.db's server catalog: the active server profile
        services.Replace(ServiceDescriptor.Singleton<Lapis.Launcher.Services.Catalog.IServerKeySource>(sp => new ProfileServerKeySource(sp)));

        // Server profiles: the servers the player has added (lapis.db, secrets protected), the active one mirrored
        // into the settings the SDK reads, and each server's proxy headers on every request to it (the SDK's own
        // connections outside IHttpClientFactory take them from IServerRequestHeaders)
        services.AddSingleton<SecretProtector>(sp => new SecretProtector(sp.GetService<ILogger<SecretProtector>>()));
        services.AddSingleton<ServerProfileStore>();
        services.AddSingleton<ServerProfileService>();
        services.AddSingleton<ServerProxyHeaders>();
        services.Replace(ServiceDescriptor.Singleton<IServerRequestHeaders>(sp => sp.GetRequiredService<ServerProxyHeaders>()));
        services.AddTransient<ServerProxyHeadersHandler>();
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<ServerProxyHeadersHandler>());
        services.AddSingleton<LapisApiClient>();
        services.AddSingleton<LapisCapabilityService>();
        services.AddSingleton<LapisUserContext>();
        services.AddSingleton<LapisClientStartup>();

        // Game records (records.db), kept up to date by the library sync and the library providers in order (the
        // retired LANCommander.db imported once for the active server, then this computer's folders), and BLAKE3
        // tree hashes of install folders computed in the background
        services.AddSingleton<TreeHashService>();
        services.AddSingleton<LocalLibrarySettings>();
        services.AddSingleton<LapisServerProvider>();
        services.AddSingleton<LocalFolderProvider>();
        services.AddSingleton<ILibraryProvider>(sp => sp.GetRequiredService<LapisServerProvider>());
        services.AddSingleton<ILibraryProvider>(sp => sp.GetRequiredService<LocalFolderProvider>());
        services.AddSingleton<LibrarySyncCoordinator>();
        services.AddSingleton<TreeHashQueue>();
        services.AddSingleton<LocalGameRunner>();
        services.AddSingleton<Boot.LapisBoot>();
        // What's reachable, for every game's capabilities (server-only actions hide when no server serves it)
        services.Replace(ServiceDescriptor.Singleton<Lapis.Launcher.Core.Catalog.ICapabilityContextSource>(sp => new Boot.LapisCapabilityContext(
            sp.GetRequiredService<Lapis.Launcher.Services.Catalog.IServerKeySource>(),
            sp.GetService<Boot.LapisBoot>(),
            sp.GetService<LocalSaveFolderSettings>(),
            sp.GetService<Lapis.Launcher.Core.P2P.IP2PService>())));

        // Save sync beyond the SDK's server sync: providers a game's SaveSyncPolicy names (a save folder, the
        // server for games the SDK doesn't sync), restored before launch and backed up after exit
        services.AddSingleton<SaveArchiveService>();
        services.AddSingleton<LocalSaveFolderSettings>();
        services.AddSingleton<LocalFolderSync>();
        services.AddSingleton<LapisServerSync>();
        services.AddSingleton<ISaveSyncProvider>(sp => sp.GetRequiredService<LocalFolderSync>());
        services.AddSingleton<ISaveSyncProvider>(sp => sp.GetRequiredService<LapisServerSync>());
        services.AddSingleton<SaveSyncCoordinator>();
        services.AddSingleton<ISettingsPageExtension, SaveBackupSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Servers.ServerSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Settings.StorageSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Settings.UpdateChannelSettingsExtension>();
        services.AddSingleton<Features.GameDetail.IGameActions, Features.GameDetail.LauncherGameActions>();
        services.AddSingleton<ISettingsPageExtension, Features.Settings.P2PSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Features.Settings.ExtensionStoreSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Features.Settings.SocialSettingsExtension>();
        services.AddSingleton<ISettingsPageExtension, Features.Settings.GbeSettingsExtension>();

        // Lapis's own updates: the latest GitHub release of the configured repository, installed in place by
        // its Windows installer (Settings → About → Lapis Updates, and a quiet check after startup)
        services.AddHttpClient(Updates.GitHubReleaseUpdateService.HttpClientName, http =>
        {
            http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Lapis-Launcher");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        });
        services.AddSingleton<Updates.LapisUpdateSettings>();
        services.AddSingleton(sp => new Updates.GitHubReleaseUpdateService(
            () => sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient(Updates.GitHubReleaseUpdateService.HttpClientName),
            sp.GetRequiredService<Updates.LapisUpdateSettings>(), sp.GetService<ILogger<Updates.GitHubReleaseUpdateService>>()));
        services.AddSingleton<ISettingsPageExtension, Updates.LapisUpdatesSettingsExtension>();

        // Discover (Steam's store, artwork streamed from Valve's CDN) and the player's external tools
        // (Settings → Sources), run from a Discover game's page with their output in Downloads
        services.AddSingleton<Discover.DiscoverLibrary>();
        // Artwork for games no server holds, saved beside upstream's media so the library and game page work offline
        services.AddSingleton(sp => new RecordArtwork(
            sp.GetRequiredService<System.Net.Http.IHttpClientFactory>(),
            () => Lapis.SDK.AppPaths.ResolveStorageLocationPath(sp.GetRequiredService<ISettingsProvider>().CurrentValue.Media.StoragePath),
            sp.GetService<SteamStore>(),
            sp.GetService<ILogger<RecordArtwork>>(),
            sp.GetService<Lapis.Launcher.Core.Catalog.ICatalogService>(),
            sp.GetService<Lapis.Launcher.Core.Catalog.IGameMetadataStore>()));
        services.AddSingleton<Sources.ExternalToolStore>();
        services.AddSingleton<Sources.ExternalToolRunHistory>();
        services.AddLapisTransfers();
        Drivers.LapisDriverServices.AddLapisDrivers(services);
        services.AddSingleton<Sources.ExternalToolRunner>();
        services.AddSingleton<ISettingsPageExtension, Sources.SourcesSettingsExtension>();
        services.AddSingleton<IGameManageSectionExtension, GameSaveBackupManageSection>();

        // Devices: this computer's id and name, sent to the server in X-Lapis-Device-* headers and edited
        // under Player Identity
        services.AddSingleton<LapisDevice>();
        services.AddSingleton<LapisDeviceService>();
        services.AddTransient<LapisDeviceHeadersHandler>();
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<LapisDeviceHeadersHandler>());

        // Player Identity: the name and SteamID64 every game is given
        services.AddSingleton<LapisPlayerIdentity>();
        services.AddSingleton<ISettingsPageExtension, PlayerIdentitySettingsExtension>();

        // Overlay: toast and drawer settings, per-game runtime overrides (env vars), live session telemetry,
        // global input while a game runs, and the drawer itself
        services.AddSingleton<LapisOverlayOptions>(sp => new LapisOverlayOptions(sp.GetRequiredService<LapisStore>(), sp.GetService<ILogger<LapisOverlayOptions>>()));
        services.AddSingleton<LapisRuntimeOverrides>();
        services.AddSingleton<LiveSessionStore>();
        services.AddSingleton<OverlayInputService>();
        services.AddSingleton<OverlayCoordinator>();
        services.AddSingleton<ISettingsPageExtension, OverlaySettingsExtension>();
        services.AddSingleton<IGameManageSectionExtension, GameRuntimeManageSection>();

        // Linux compatibility: Proton / umu-run / Wine discovery, per-game prefixes, launch wrapping (in the process
        // starter below), Windows save paths into the prefix, and the Wine named pipe relay
        services.AddSingleton<LapisCompatibilitySettings>(sp => new LapisCompatibilitySettings(sp.GetRequiredService<LapisStore>(), sp.GetService<ILogger<LapisCompatibilitySettings>>()));
        services.AddSingleton<LapisCompatibility>(sp => new LapisCompatibility(sp.GetRequiredService<LapisCompatibilitySettings>(), sp,
            sp.GetRequiredService<ILogger<LapisCompatibility>>(), sp.GetService<LapisDevTrace>()));

        if (LapisCompatibility.IsSupported)
        {
            services.AddTransient(sp => new PrefixSaveEnvironmentHandler(sp.GetRequiredService<LapisCompatibility>().SaveEnvironment));
            services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<PrefixSaveEnvironmentHandler>());
            services.AddSingleton<ISettingsPageExtension, CompatibilitySettingsExtension>();
        }

        // Bridge Profiles: the transports are bridges like any other; plugins may register more IGameBridges
        services.AddSingleton<BridgeProfileStore>();
        services.AddSingleton<BridgeRuntime>();
        services.AddSingleton<BridgeConnectionTester>();
        services.AddSingleton<BridgeScanner>();
        services.AddSingleton<NamedPipeBridge>();
        services.AddSingleton<UnixSocketBridge>();
        services.AddSingleton<LocalHttpBridge>();
        services.AddSingleton<FileWatchBridge>();
        services.AddSingleton<IGameBridge>(sp => sp.GetRequiredService<NamedPipeBridge>());
        services.AddSingleton<IGameBridge>(sp => sp.GetRequiredService<UnixSocketBridge>());
        services.AddSingleton<IGameBridge>(sp => sp.GetRequiredService<LocalHttpBridge>());
        services.AddSingleton<IGameBridge>(sp => sp.GetRequiredService<FileWatchBridge>());
        DecorateGameProcessStarter(services);

        // Achievements: unlock queue and sync, toasts, and the game page's card and tab
        services.AddSingleton<AchievementToastService>();
        services.AddSingleton<AchievementService>();
        services.AddSingleton<IGameDetailTabExtension, AchievementsTabExtension>();

        // Game page → Info, and Settings → Games → Scan Install Directories
        services.AddSingleton<IGameDetailTabExtension, GameInfoTabExtension>();
        services.AddSingleton<InstallScanService>();

        // Settings → Integrations
        services.AddSingleton<ISettingsPageExtension, IntegrationsSettingsExtension>();
        services.AddSingleton<DiagnosticsBundle>();

        return services;
    }

    /// <summary>
    /// The server proxy headers for the SDK's settings fetch, which is set up before the services exist (it
    /// adds none until they do).
    /// </summary>
    public static IServerRequestHeaders? ServerRequestHeaders() => App.Services?.GetService<IServerRequestHeaders>();

    /// <summary>Starts what has to run from launch on. Called once the service provider is built.</summary>
    public static void StartCustomClient(IServiceProvider services)
    {
        // First: the rest ask it which server is active
        try
        {
            services.GetRequiredService<ServerProfileService>().Start();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<ServerProfileService>>()?.LogError(ex, "[Servers] Server profiles couldn't start");
        }

        try
        {
            services.GetRequiredService<LapisClientStartup>().Start();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<LapisClientStartup>>()?.LogError(ex, "Lapis features couldn't start");
        }

        // Transfers the launcher closed under become Interrupted (Resume / Discard) before anything shows them
        try
        {
            System.Threading.Tasks.Task.Run(() => services.GetRequiredService<Lapis.Launcher.Core.Acquisition.TransferManager>().RecoverAsync()).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<Lapis.Launcher.Core.Acquisition.TransferManager>>()?.LogError(ex, "[Transfers] Interrupted transfers couldn't be recovered");
        }

        try
        {
            services.GetRequiredService<Boot.LapisBoot>().Start();
            services.GetRequiredService<TreeHashQueue>().Start();
            services.GetRequiredService<SaveSyncCoordinator>().Start();
            services.GetRequiredService<LibrarySyncCoordinator>().Start();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<LibrarySyncCoordinator>>()?.LogError(ex, "[Records] Game records couldn't start");
        }

        try
        {
            services.GetRequiredService<OverlayCoordinator>().Start();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<OverlayCoordinator>>()?.LogError(ex, "[Overlay] The in-game overlay couldn't start");
        }

        Drivers.LapisDriverServices.StartLapisDrivers(services);

        // Off the startup path: a delayed check whose failures (offline) are only logged
        try
        {
            services.GetService<Updates.GitHubReleaseUpdateService>()?.StartBackgroundCheck();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<Updates.GitHubReleaseUpdateService>>()?.LogDebug(ex, "[Updates] The update check couldn't start");
        }
    }

    /// <summary>
    /// Puts <see cref="BridgeEnvironmentProcessStarter"/> in front of the launcher's own starter (the
    /// Interposer's on Windows), so bridge environment variables reach every game however it's started.
    /// </summary>
    private static void DecorateGameProcessStarter(IServiceCollection services)
    {
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(IGameProcessStarter));

        if (existing != null)
            services.Remove(existing);

        services.AddSingleton<IGameProcessStarter>(sp =>
        {
            IGameProcessStarter? inner = existing switch
            {
                null => null,
                { ImplementationInstance: IGameProcessStarter instance } => instance,
                { ImplementationFactory: { } factory } => (IGameProcessStarter)factory(sp),
                { ImplementationType: { } type } => (IGameProcessStarter)ActivatorUtilities.CreateInstance(sp, type),
                _ => null,
            };

            return new BridgeEnvironmentProcessStarter(inner, sp.GetRequiredService<BridgeRuntime>(), sp.GetRequiredService<ILogger<BridgeEnvironmentProcessStarter>>(),
                sp.GetService<LapisDevTrace>(), sp.GetService<LapisPlayerIdentity>(), sp.GetService<LapisRuntimeOverrides>(), sp.GetService<LapisCompatibility>());
        });
    }
}
