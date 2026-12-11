using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Services.Extensions;
using Lapis.SDK;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// The active server's games. The library sync (<c>ImportService</c>) writes them into <c>records.db</c> as it
/// fetches them; this provider brings over the retired <c>LANCommander.db</c> once, under the active server's key
/// (<see cref="LegacyDatabaseImporter"/>: read only, the file is left where it is), for installs that predate
/// records.db and only got a server after the first start. Unavailable with no server.
/// </summary>
public sealed class LapisServerProvider(
    IServiceProvider services,
    LegacyDatabaseImporter importer,
    ILogger<LapisServerProvider> logger) : ILibraryProvider
{
    private LibraryProviderState _state = LibraryProviderState.Ready;

    public string Provider => SourceProviders.LapisServer;

    public string Scope => services.GetService<ServerProfileService>()?.ActiveServerKey
                           ?? ServerCatalogWriter.ServerKey(ServerProfileService.ActiveAddressOf(services));

    public string DisplayName => services.GetService<ServerProfileService>()?.Active?.DisplayName ?? Scope;

    public LibraryProviderCapabilities Capabilities
        => LibraryProviderCapabilities.Launch | LibraryProviderCapabilities.Install | LibraryProviderCapabilities.Saves
           | LibraryProviderCapabilities.Achievements | LibraryProviderCapabilities.Catalogue;

    public LibraryProviderState State => string.IsNullOrEmpty(Scope) ? LibraryProviderState.Unavailable : _state;

    public event EventHandler? StateChanged;

    public async Task<LibrarySyncResult> SyncAsync(LibrarySyncReason reason, CancellationToken cancellationToken = default)
    {
        var scope = Scope;

        if (string.IsNullOrEmpty(scope))
            return LibrarySyncResult.Empty;

        try
        {
            if (await importer.IsImportedAsync(cancellationToken))
                return LibrarySyncResult.Empty;

            var settings = services.GetService<SettingsProvider<global::Lapis.Launcher.Settings.Settings>>()?.CurrentValue;

            if (settings == null)
                return LibrarySyncResult.Empty;

            SetState(LibraryProviderState.Syncing);

            var connection = new DbConnectionStringBuilder { ConnectionString = settings.Database.ConnectionString };
            var legacyPath = IServiceProviderExtensions.LegacyDatabasePath(connection);

            logger.LogDebug("[Records] Importing {File} once ({Reason})", LegacyDatabaseImporter.FileName, reason);

            var result = await importer.ImportOnceAsync(legacyPath, scope, AppPaths.GetConfigPath(settings.Media.StoragePath), cancellationToken);

            SetState(LibraryProviderState.Ready);
            return result;
        }
        catch (OperationCanceledException)
        {
            SetState(LibraryProviderState.Ready);
            throw;
        }
        catch (Exception ex)
        {
            SetState(LibraryProviderState.Failed);
            logger.LogError(ex, "[Records] LANCommander.db couldn't be imported ({Reason})", reason);
            return LibrarySyncResult.Empty;
        }
    }

    private void SetState(LibraryProviderState state)
    {
        if (_state == state)
            return;

        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
