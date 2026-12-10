using Lapis.PluginManagement;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Extensions;
using Lapis.SDK.Plugins;
using Lapis.SDK.Services;
using Lapis.Server.Clients;
using Lapis.Server.ImportExport.Extensions;
using Lapis.Server.Plugins;
using Lapis.Server.Plugins.Data;
using Lapis.Server.Plugins.Installation;
using Lapis.Server.Plugins.Records;
using Lapis.Server.Providers;
using Lapis.Server.Services.Abstractions;
using Lapis.Server.Services.Extensions;
using Lapis.Server.Services.Providers;
using Lapis.Server.UI.Extensions;

namespace Lapis.Server.Startup;

public static class Services
{
    public static WebApplicationBuilder AddLANCommanderServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IServerAddressProvider, ServerAddressProvider>();
        builder.Services.AddSingleton<IVersionProvider, VersionProvider>();
        builder.Services.AddScoped<ServerChatClient>();
        builder.Services.AddScoped<IChatClient>(provider => provider.GetRequiredService<ServerChatClient>());
        builder.Services.AddScoped<Lapis.Server.UI.Controls.ChatUnreadState>();
        builder.Services.AddScoped<Lapis.Server.Endpoints.DownloadThrottle>();
        
        builder.Services.AddLANCommanderClient<Settings.Settings>();
        builder.Services.AddLANCommanderServer();
        builder.Services.AddLANCommanderImportExport();
        builder.Services.AddLANCommanderServerUI();

        // What the server offers plugins through Lapis.Server.Plugins, so they never need
        // its service or data assemblies
        builder.Services.AddScoped<IPackageImporter, PackageImporter>();
        builder.Services.AddScoped<IPackageExporter, PackageExporter>();
        builder.Services.AddSingleton<IRecurringJobScheduler, RecurringJobScheduler>();
        builder.Services.AddTransient<PluginRecurringJobRunner>();
        builder.Services.AddScoped<IStorageLocationProvider, StorageLocationProvider>();
        builder.Services.AddScoped<IMetadataLookup, MetadataLookup>();
        builder.Services.AddSingleton(_ => new PasswordCheckRateLimiter(TimeProvider.System));
        builder.Services.AddScoped<IUserDirectory, UserDirectory>();
        builder.Services.AddScoped<IRedistributableProvider, RedistributableProvider>();
        builder.Services.AddScoped<IGameProvider, GameProvider>();
        builder.Services.AddScoped<IGameVersionProvider, GameVersionProvider>();
        builder.Services.AddScoped<IArchiveProvider, ArchiveProvider>();
        builder.Services.AddScoped<ITaxonomyProvider, TaxonomyProvider>();
        builder.Services.AddScoped<IToolProvider, ToolProvider>();
        builder.Services.AddScoped<IServerProvider, ServerProvider>();
        builder.Services.AddScoped<IActionProvider, ActionProvider>();
        builder.Services.AddScoped<IScriptProvider, ScriptProvider>();
        builder.Services.AddScoped<ISavePathProvider, SavePathProvider>();
        builder.Services.AddScoped<IMultiplayerModeProvider, MultiplayerModeProvider>();
        builder.Services.AddScoped<IKeyProvider, KeyProvider>();
        builder.Services.AddScoped<IMediaProvider, MediaProvider>();
        builder.Services.AddScoped<IMatchStatisticsSink, MatchStatisticsSink>();
        builder.Services.AddScoped<IMatchStatisticsProvider, MatchStatisticsProvider>();
        builder.Services.AddScoped<RecordOwners>();

        // And what plugins offer the server: their media sources join the media search
        builder.Services.AddScoped<IMediaGrabberProvider, PluginMediaGrabbers>();

        // their metadata sources join the built-in providers
        builder.Services.AddScoped<IMetadataProviderSource, PluginMetadataProviders>();

        // and their server engines join the built-in Local and Remote ones
        builder.Services.AddSingleton<PluginServerEngines>();
        builder.Services.AddSingleton<IServerEngineProvider>(provider => provider.GetRequiredService<PluginServerEngines>());

        // their pages join every server's own
        builder.Services.AddSingleton<PluginServerSections>();

        // and the places they import from join the import dialog's Upload and Local File
        builder.Services.AddSingleton<PluginImportSources>();

        // Each plugin's own settings, in PluginData/{PluginId}/Settings.yaml
        builder.Services.AddSingleton(typeof(IPluginSettings<>), typeof(PluginSettings<>));

        builder.Services.AddHttpClient();
        builder.Services.AddHttpContextAccessor();
        builder.AddServiceDefaults();

        // Plugins installed or removed from the plugins page since the last start are moved into
        // place before discovery, while none of their files are loaded
        var pluginStaging = PluginStaging.CreateDefault();

        using (var loggerFactory = LoggerFactory.Create(logging => logging.AddSimpleConsole()))
            pluginStaging.ApplyPending(loggerFactory.CreateLogger("Lapis.Plugins"));

        builder.Services.AddSingleton(pluginStaging);
        builder.Services.AddSingleton<PluginPackageService>();

        // Launcher plugins aren't installed on the server; their packages are kept for launchers
        builder.Services.AddSingleton<LauncherPluginCache>();

        // Plugin framework: discover drop-in plugins and let them register services. Must run last,
        // while the service collection is still open (the provider is built immediately after).
        var pluginLoader = PluginBootstrap.ConfigurePlugins(builder.Services, PluginHost.Server);

        // The plugins' database contexts, which they asked for while configuring their services; the
        // server registers them itself, gated until their migrations are checked and applied
        PluginDataCatalog.Register(builder.Services, pluginLoader);

        return builder;
    }
}