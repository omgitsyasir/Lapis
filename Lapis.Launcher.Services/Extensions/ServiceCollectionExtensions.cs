using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Catalog;
using Lapis.Launcher.Services.Import;
using Lapis.Launcher.Services.Packaging;
using Lapis.Launcher.Services.Interposer;
using Lapis.Launcher.Services.ScriptDebugging;
using Lapis.SDK.Abstractions;
using Lapis.SDK.PowerShell.Debugging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Lapis.SDK.PowerShell;

namespace Lapis.Launcher.Services.Extensions
{
    public class LANCommanderOptions
    {
        public ILogger? Logger { get; set; }
        public string? ServerAddress { get; set; }

        /// <summary>Where records.db is; the Lapis data folder's when not set.</summary>
        public string? RecordsPath { get; set; }
    }

    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddLANCommanderLauncher(this IServiceCollection services, Action<LANCommanderOptions>? configure = null)
        {
            #region Register Client
            var options = new LANCommanderOptions();

            configure?.Invoke(options);

            // records.db is the launcher's only database
            if (services.All(d => d.ServiceType != typeof(GameRecordStore)))
                services.AddLapisRecords(options.RecordsPath);

            if (services.All(d => d.ServiceType != typeof(IServerKeySource)))
                services.AddSingleton<IServerKeySource, SettingsServerKeySource>();

            services.AddSingleton<LauncherGameStore>();

            services.AddSingleton<MessageBusService>();
            services.AddSingleton<AuthenticationService>();
            services.AddSingleton<KeepAliveService>();
            #endregion

            services.AddSingleton<ICurrentProcessInfo, CurrentProcessInfo>();
            services.AddSingleton<IElevatedProcessLauncher, ElevatedProcessLauncher>();

            #region Packaging
            // Singleton because a capture session outlives any DI scope, and because several
            // workers report into one merged change set. Selected by platform so view models
            // can bind to IsSupported instead of branching on the OS.
            if (OperatingSystem.IsWindows())
            {
                services.AddSingleton<IPackagingWorkerFactory, PackagingWorkerFactory>();
                services.AddSingleton<IPackagingSessionService, PackagingSessionService>();
            }
            else
            {
                services.AddSingleton<IPackagingSessionService, UnsupportedPackagingSessionService>();
            }
            #endregion

            // Games start under the Interposer when the player's settings for it call for that, and LAN
            // games join the server's network relay through it. The Interposer is Windows only.
            services.AddSingleton<InterposerLaunchService>();
            services.AddSingleton<InterposerSessionService>();
            services.AddSingleton<PresenceForwarder>();
            services.AddSingleton<ServerConnectionWatcher>();
            services.AddSingleton<MatchForwarder>();

            if (OperatingSystem.IsWindows())
                services.AddSingleton<IGameProcessStarter, InterposerGameProcessStarter>();

            // Who on the server is playing what, for chat and game details
            services.AddSingleton<PresenceService>();

            services.AddSingleton<IScriptInterceptor, ElevatedScriptInterceptor>();

            // Lets scripts query the local library (Get-LocalGame).
            services.AddSingleton<ILocalLibraryProvider, LocalLibraryProvider>();

            // Script debugger windows register here; scripts for a game whose window is open attach to it.
            // An elevated child process replaces this with a broker that talks to the launcher over a pipe.
            services.AddSingleton<ScriptDebugBroker>();
            services.AddSingleton<IScriptDebugBroker>(sp => sp.GetRequiredService<ScriptDebugBroker>());
            services.AddScoped<ScriptDebugWorkspaceService>();
            services.AddScoped<ScriptDebugRunner>();

            services.AddSingleton<ImportManagerService>();
            services.AddScoped<CommandLineService>();
            services.AddScoped<InstallService>();
            services.AddScoped<AutoUpdateService>();
            services.AddScoped<GameService>();
            services.AddScoped<ImportService>();
            services.AddScoped<LibraryService>();
            services.AddScoped<UserService>();
            services.AddScoped<DepotService>();
            services.AddScoped<MediaService>();
            services.AddScoped<PlaySessionService>();
            services.AddScoped<ProfileService>();
            services.AddScoped<ToolService>();
            services.AddScoped<SaveService>();
            services.AddSingleton<UpdateService>();
            

            return services;
        }
    }
}
