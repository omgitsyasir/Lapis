using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Data;
using Lapis.Launcher.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// The active server's games, as upstream's <c>LANCommander.db</c> holds them: adopted into <c>records.db</c> by
/// <see cref="LegacyGameAdopter"/>, under the active server's key, once upstream's own startup has migrated
/// <c>LANCommander.db</c>. Games from other servers stay in the records, bound to their own keys. Unavailable
/// with no server.
/// </summary>
public sealed class LapisServerProvider(
    IServiceProvider services,
    LegacyGameAdopter adopter,
    ILogger<LapisServerProvider> logger) : ILibraryProvider
{
    /// <summary>How long a sync waits for upstream's <c>LANCommander.db</c> migrations before giving up for this run.</summary>
    internal static TimeSpan LegacyMigrationWait { get; set; } = TimeSpan.FromMinutes(5);

    private LibraryProviderState _state = LibraryProviderState.Ready;

    public string Provider => SourceProviders.LapisServer;

    public string Scope => services.GetService<ServerProfileService>()?.ActiveServerKey
                           ?? LegacyGameAdopter.ServerKey(ServerProfileService.ActiveAddressOf(services));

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
            SetState(LibraryProviderState.Syncing);

            using var serviceScope = services.CreateScope();

            var legacy = serviceScope.ServiceProvider.GetService<DatabaseContext>();

            if (legacy == null || !await WaitForLegacyMigrationsAsync(legacy, cancellationToken))
            {
                SetState(LibraryProviderState.Ready);
                return LibrarySyncResult.Empty;
            }

            logger.LogDebug("[Records] Adopting LANCommander.db games ({Reason})", reason);

            var result = await adopter.AdoptAsync(legacy, scope, cancellationToken);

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
            logger.LogError(ex, "[Records] The server's games couldn't be recorded ({Reason})", reason);
            return LibrarySyncResult.Empty;
        }
    }

    /// <summary>Upstream migrates LANCommander.db during its own startup, after this has started.</summary>
    private async Task<bool> WaitForLegacyMigrationsAsync(DatabaseContext legacy, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + LegacyMigrationWait;

        while (true)
        {
            try
            {
                if (!(await legacy.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
                    return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "[Records] LANCommander.db isn't readable yet");
            }

            if (DateTime.UtcNow > deadline)
            {
                logger.LogWarning("[Records] LANCommander.db still has pending migrations; its games will be adopted on the next install or start");
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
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
