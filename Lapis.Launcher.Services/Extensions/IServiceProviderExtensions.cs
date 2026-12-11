using Emzi0767.NtfsDataStreams;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Lapis.Launcher.Models;
using Lapis.SDK;
using Lapis.SDK.Providers;

namespace Lapis.Launcher.Services.Extensions
{
    public static class IServiceProviderExtensions
    {
        /// <summary>
        /// Where the retired <c>LANCommander.db</c> is (the settings' old connection string, under the data folder).
        /// It's only ever read, once, by <see cref="LegacyDatabaseImporter"/>.
        /// </summary>
        public static string LegacyDatabasePath(DbConnectionStringBuilder connectionString)
        {
            var dataSource = connectionString.ContainsKey("Data Source") ? connectionString["Data Source"] as string : null;

            if (string.IsNullOrWhiteSpace(dataSource))
                dataSource = LegacyDatabaseImporter.FileName;

            return Path.IsPathRooted(dataSource) ? dataSource : AppPaths.GetConfigPath(dataSource);
        }

        public static IServiceProvider InitializeLANCommander(this IServiceProvider serviceProvider)
        {
            var settingsProvider = serviceProvider.GetService<SettingsProvider<Settings.Settings>>();
            
            var connectionStringBuilder = new DbConnectionStringBuilder();
                
            connectionStringBuilder.ConnectionString = settingsProvider.CurrentValue.Database.ConnectionString;

            using (var scope = serviceProvider.CreateScope())
            {
                var logger = scope.ServiceProvider.GetService<ILogger>();

                #region Scaffold Required Directories
                try
                {
                    logger?.LogDebug("Scaffolding required directories...");

                    List<string> requiredDirectories = new List<string>()
                    {
                        settingsProvider.CurrentValue.Debug.LoggingPath,
                        settingsProvider.CurrentValue.Media.StoragePath,
                        settingsProvider.CurrentValue.Database.BackupsPath,
                        settingsProvider.CurrentValue.Updates.StoragePath
                    };

                    requiredDirectories.AddRange(settingsProvider.CurrentValue.Games.InstallDirectories);

                    foreach (var directory in requiredDirectories)
                    {
                        var path = AppPaths.GetConfigPath(directory);

                        if (!Directory.Exists(path))
                        {
                            logger?.LogDebug("Creating path {Path}", path);
                            Directory.CreateDirectory(path);
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Could not scaffold required directories");
                }
                #endregion

                #region Migrate records.db and import LANCommander.db once
                try
                {
                    // records.db is the launcher's only database; GameRecordStore backs it up before migrating
                    var records = scope.ServiceProvider.GetRequiredService<GameRecordStore>();
                    records.EnsureMigrated();

                    var legacyPath = LegacyDatabasePath(connectionStringBuilder);
                    var serverKey = scope.ServiceProvider.GetService<IServerKeySource>()?.Current ?? "";

                    if (File.Exists(legacyPath) && serverKey.Length > 0)
                    {
                        var importer = scope.ServiceProvider.GetRequiredService<LegacyDatabaseImporter>();
                        var mediaFolder = AppPaths.GetConfigPath(settingsProvider.CurrentValue.Media.StoragePath);

                        Task.Run(() => importer.ImportOnceAsync(legacyPath, serverKey, mediaFolder)).GetAwaiter().GetResult();
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Could not migrate records.db or import LANCommander.db; the import is retried on the next start");
                }
                #endregion

                if (settingsProvider.CurrentValue.LaunchCount == 0)
                {
                    var workingDirectory = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);

                    logger?.LogDebug("Current working directory is {WorkingDirectory}", workingDirectory);

                    #region Fix Zone Identifier
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        try
                        {
                            logger?.LogDebug("Attempting to fix security zone identifier all files...");

                            var files = Directory.GetFiles(workingDirectory, "*", SearchOption.AllDirectories);

                            foreach (var file in files)
                            {
                                try
                                {
                                    var fileInfo = new FileInfo(file);

                                    fileInfo.GetDataStream("Zone.Identifier")?.Delete();
                                }
                                catch (Exception ex)
                                {
                                    logger?.LogError(ex, "Could not fix zone identifier");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            logger?.LogError(ex, "Could not get files to fix zone identifier");
                        }
                    }
                    #endregion
                }
            }

            return serviceProvider;
        }
    }
}
