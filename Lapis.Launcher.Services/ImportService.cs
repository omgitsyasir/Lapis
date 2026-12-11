using Lapis.Launcher.Models;
using Microsoft.Extensions.Logging;
using Lapis.Launcher.Services.Catalog;
using Lapis.Launcher.Services.Import;
using Lapis.SDK;
using Lapis.SDK.Services;

namespace Lapis.Launcher.Services
{
    /// <summary>
    /// The library sync with the active server: each changed game's manifest is written into its record in
    /// <c>records.db</c> (<see cref="LauncherGameStore.ImportServerGameAsync"/>), its media cached, the player's
    /// library membership and play sessions brought over, and installed games' config refreshed.
    /// </summary>
    public class ImportService(
        ILogger<ImportService> logger,
        LauncherGameStore store,
        MediaService mediaService,
        GameClient gameClient,
        ToolClient toolClient,
        RedistributableClient redistributableClient,
        LibraryClient libraryClient,
        PlaySessionClient playSessionClient) : BaseService(logger)
    {
        private const int MaxConcurrentManifestFetches = 8;
        private const int MaxConcurrentMediaDownloads = 4;

        private ImportProgress _importProgress = new();
        public ImportProgress Progress => _importProgress;

        public AsyncEventHandler<ImportStatusUpdate> OnImportStarted { get; } = new();
        public AsyncEventHandler<ImportStatusUpdate> OnImportStatusUpdate { get; } = new();
        public AsyncEventHandler<ImportStatusUpdate> OnImportComplete { get; } = new();
        public AsyncEventHandler<ImportStatusUpdate> OnImportError { get; } = new();

        public async Task ImportAsync()
        {
            await ImportLibraryAsync();
        }

        public async Task ImportLibraryAsync()
        {
            var remoteLibrary = (await libraryClient.GetAsync())?.ToList() ?? [];

            Logger?.LogInformation("Starting library import");

            var gameIds = remoteLibrary.Select(g => g.Id).ToList();
            var importedOnMap = await store.GetImportedOnAsync(gameIds);
            var missingLatestVersionId = await store.GetMissingLatestVersionIdAsync(gameIds);

            var gamesToImport = remoteLibrary.Where(game =>
            {
                if (NeedsImport(game, importedOnMap, missingLatestVersionId))
                    return true;

                Logger?.LogDebug("Skipping unchanged game {GameId}", game.Id);
                return false;
            }).ToList();

            Logger?.LogInformation("Importing {Count} games ({Skipped} skipped as unchanged)",
                gamesToImport.Count, remoteLibrary.Count - gamesToImport.Count);

            // Fetch manifests concurrently, then write them one at a time in library order
            var semaphore = new SemaphoreSlim(MaxConcurrentManifestFetches);
            var manifests = new SDK.Models.Manifest.Game?[gamesToImport.Count];

            await Task.WhenAll(gamesToImport.Select(async (game, index) =>
            {
                await semaphore.WaitAsync();

                try
                {
                    manifests[index] = await gameClient.GetManifestAsync(game.Id);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not add game with ID {GameId} to import queue", game.Id);
                }
                finally
                {
                    semaphore.Release();
                }
            }));

            await ImportManifestsAsync(manifests.Where(m => m != null).Select(m => m!).ToList(), inLibrary: true);

            // Make the local library membership match the remote library exactly
            await ReconcileLibraryMembershipAsync(gameIds);

            await RefreshInstalledGamesAsync(gameIds);

            // Sync play sessions for all library games
            await SyncPlaySessionsAsync(gameIds);
        }

        /// <summary>
        /// Writes manifests into records.db, raising the import events per game, then downloads the media that
        /// isn't cached yet.
        /// </summary>
        internal async Task ImportManifestsAsync(IReadOnlyList<SDK.Models.Manifest.Game> manifests, bool? inLibrary)
        {
            var total = manifests.Count;
            var pendingMedia = new List<Legacy.Media>();
            var storage = mediaService.GetStoragePath();

            await OnImportStarted.InvokeAsync(new ImportStatusUpdate { Index = 0, Total = total });

            for (var index = 0; index < total; index++)
            {
                var manifest = manifests[index];
                var item = new ImportItemInfo<SDK.Models.Manifest.Game>
                {
                    Key = $"Game/{manifest.Id}",
                    Name = manifest.Title,
                    Type = "Game",
                    Manifest = manifest,
                    Record = manifest,
                    GameId = manifest.Id,
                };

                await OnImportStatusUpdate.InvokeAsync(new ImportStatusUpdate { CurrentItem = item, Index = index, Total = total });

                try
                {
                    pendingMedia.AddRange(await store.ImportServerGameAsync(manifest, inLibrary, storage));

                    if (manifest.Tools is { Count: > 0 } tools)
                        await store.LinkToolsAsync(manifest.Id, tools);

                    item.Processed = true;
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Error importing game {GameTitle} ({GameId})", manifest.Title, manifest.Id);

                    await OnImportError.InvokeAsync(new ImportStatusUpdate { CurrentItem = item, Index = index, Total = total, Error = ex.Message });
                }
            }

            await OnImportComplete.InvokeAsync(new ImportStatusUpdate { Index = total, Total = total });

            await DownloadMediaAsync(pendingMedia);
        }

        private async Task DownloadMediaAsync(IReadOnlyCollection<Legacy.Media> media)
        {
            if (media.Count == 0)
                return;

            Logger?.LogInformation("Downloading {Count} media files", media.Count);

            var semaphore = new SemaphoreSlim(MaxConcurrentMediaDownloads);

            await Task.WhenAll(media.Select(async item =>
            {
                await semaphore.WaitAsync();

                try
                {
                    await mediaService.DownloadAsync(item);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Failed to download media {MediaId}", item.Id);
                }
                finally
                {
                    semaphore.Release();
                }
            }));
        }

        /// <summary>
        /// Whether a library game needs its manifest fetched: it's new, changed on the server since the last
        /// import, or was imported without the offered version's id (which an unchanged game would otherwise
        /// never pick up).
        /// </summary>
        internal static bool NeedsImport(
            SDK.Models.EntityReference game,
            IReadOnlyDictionary<Guid, DateTime> importedOnMap,
            IReadOnlySet<Guid> missingLatestVersionId)
            => !importedOnMap.TryGetValue(game.Id, out var importedOn)
               || game.UpdatedOn > importedOn
               || missingLatestVersionId.Contains(game.Id);

        internal async Task ReconcileLibraryMembershipAsync(IReadOnlyCollection<Guid> remoteGameIds)
        {
            // The library endpoint returns an empty list both when the library is genuinely empty and when it
            // fails server-side, so an empty result is never taken as authoritative
            if (remoteGameIds.Count == 0)
            {
                Logger?.LogDebug("Skipping library reconciliation because the remote library returned no games");
                return;
            }

            var (added, removed) = await store.ReconcileLibraryAsync(remoteGameIds);

            if (removed > 0)
                Logger?.LogInformation("Removed {Count} game(s) from the local library that are no longer present on the server", removed);

            if (added > 0)
                Logger?.LogInformation("Added {Count} game(s) to the local library that were already cached locally", added);
        }

        /// <summary>
        /// Rewrites the on-disk manifest and scripts of each installed library game (and its installed addons)
        /// from the version it is installed on. The manifest carries the version's game option schema and its
        /// redistributables with their option schemas and the game's values for them. A frozen install gets its
        /// own version's config, never the latest's.
        /// </summary>
        internal async Task RefreshInstalledGamesAsync(IReadOnlyCollection<Guid> libraryGameIds)
        {
            if (libraryGameIds.Count == 0)
                return;

            List<Legacy.Game> installedGames;

            try
            {
                var ids = libraryGameIds.ToHashSet();

                installedGames = await store.ListAsync(g => g.FromServer && g.Installed && g.InstallDirectory != null
                    && (ids.Contains(g.Id) || (g.BaseGameId != null && ids.Contains(g.BaseGameId.Value))));
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "Could not load installed games to refresh their config");
                return;
            }

            var semaphore = new SemaphoreSlim(MaxConcurrentManifestFetches);
            // Installing a redistributable downloads files and runs its scripts, and the client tracks one
            // install's progress at a time, so installs and uninstalls across games run one after another
            var redistributableLock = new SemaphoreSlim(1);

            var tasks = GroupByInstall(installedGames).Select(async group =>
            {
                await semaphore.WaitAsync();

                try
                {
                    await RefreshInstallAsync(group.RootId, group.Games, redistributableLock);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not refresh the config of installed game {GameId}", group.RootId);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(tasks);
        }

        /// <summary>
        /// Groups installed games by install: an installed addon goes with its installed base game, whose
        /// redistributables it shares; anything else stands alone.
        /// </summary>
        internal static List<(Guid RootId, List<Legacy.Game> Games)> GroupByInstall(IEnumerable<Legacy.Game> installedGames)
        {
            var games = installedGames.ToList();
            var installedIds = games.Select(g => g.Id).ToHashSet();

            return games
                .GroupBy(g => g.BaseGameId is Guid baseId && baseId != g.Id && installedIds.Contains(baseId) ? baseId : g.Id)
                // The root first, so addons are refreshed after the game they extend
                .Select(group => (group.Key, group.OrderBy(g => g.Id == group.Key ? 0 : 1).ToList()))
                .ToList();
        }

        /// <summary>
        /// Refreshes one install: the game's and its addons' config from their installed versions, then the
        /// redistributables (installing the ones the version now lists, uninstalling the ones it dropped, and
        /// refreshing the config of the rest) and the installed tools. An install whose game is running is left
        /// alone, so nothing is installed or removed under it.
        /// </summary>
        private async Task RefreshInstallAsync(Guid rootId, List<Legacy.Game> games, SemaphoreSlim redistributableLock)
        {
            if (games.FirstOrDefault(g => gameClient.IsRunning(g.Id)) is { } running)
            {
                Logger?.LogDebug("Skipping config refresh for {GameId}: {RunningGameId} is running", rootId, running.Id);
                return;
            }

            var root = games.FirstOrDefault(g => g.Id == rootId);
            var rootHasManifest = root != null && SDK.Helpers.ManifestHelper.Exists(root.InstallDirectory!, root.Id);

            // What the install listed before the refresh, to tell which redistributables the version dropped
            var previousRedistributableIds = rootHasManifest
                ? await GetRedistributableIdsAsync(root!)
                : [];

            var rootRefreshed = false;

            foreach (var game in games)
            {
                try
                {
                    var refreshed = await RefreshInstalledGameAsync(game);

                    if (game.Id == rootId)
                        rootRefreshed = refreshed;
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not refresh the config of installed game {GameTitle} ({GameId})", game.Title, game.Id);
                }
            }

            if (!rootHasManifest)
                return;

            var installDirectory = root!.InstallDirectory!;
            var justInstalled = new HashSet<Guid>();

            // Only a manifest that now describes the installed version says what the install should have
            if (rootRefreshed)
            {
                await redistributableLock.WaitAsync();

                try
                {
                    var plan = await gameClient.SyncRedistributablesAsync(installDirectory, root.Id, previousRedistributableIds);

                    justInstalled.UnionWith(plan.Install);

                    if (plan.Install.Count > 0 || plan.Uninstall.Count > 0)
                        Logger?.LogInformation("Synced redistributables of {GameTitle} ({GameId}) with its version: {Installed} installed, {Uninstalled} uninstalled",
                            root.Title, root.Id, plan.Install.Count, plan.Uninstall.Count);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not sync the redistributables of {GameTitle} ({GameId})", root.Title, root.Id);
                }
                finally
                {
                    redistributableLock.Release();
                }
            }

            ICollection<SDK.Models.Manifest.Game> manifests;

            try
            {
                manifests = await gameClient.GetManifestsAsync(installDirectory, root.Id);
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "Could not read the manifests of {GameTitle} ({GameId}) to refresh its redistributables and tools", root.Title, root.Id);
                return;
            }

            // A redistributable installed just now already has fresh config
            var redistributableIds = manifests
                .SelectMany(m => m?.Redistributables ?? [])
                .Select(r => r.Id)
                .Distinct()
                .Where(id => !justInstalled.Contains(id) && SDK.Helpers.ManifestHelper.Exists(installDirectory, id));

            foreach (var redistributableId in redistributableIds)
            {
                try
                {
                    await redistributableClient.RefreshConfigAsync(installDirectory, redistributableId);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not refresh the config of redistributable {RedistributableId} for {GameId}", redistributableId, root.Id);
                }
            }

            // Tools are only refreshed where installed; whether to install one is up to the player
            var toolIds = manifests
                .Where(m => m?.Id == root.Id)
                .SelectMany(m => m.Tools ?? [])
                .Select(t => t.Id)
                .Distinct()
                .Where(id => SDK.Helpers.ManifestHelper.Exists(installDirectory, id));

            foreach (var toolId in toolIds)
            {
                try
                {
                    await toolClient.RefreshManifestAndScriptsAsync(installDirectory, toolId);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Could not refresh the config of tool {ToolId} for {GameId}", toolId, root.Id);
                }
            }
        }

        private async Task<List<Guid>> GetRedistributableIdsAsync(Legacy.Game game)
        {
            try
            {
                var manifests = await gameClient.GetManifestsAsync(game.InstallDirectory!, game.Id);

                return manifests
                    .SelectMany(m => m?.Redistributables ?? [])
                    .Select(r => r.Id)
                    .Distinct()
                    .ToList();
            }
            catch (Exception ex)
            {
                Logger?.LogWarning(ex, "Could not read the redistributables {GameId} listed before the refresh; none will be uninstalled", game.Id);
                return [];
            }
        }

        /// <returns>Whether the game's config was refreshed from its installed version.</returns>
        private async Task<bool> RefreshInstalledGameAsync(Legacy.Game game)
        {
            if (!SDK.Helpers.ManifestHelper.Exists(game.InstallDirectory!, game.Id))
            {
                Logger?.LogDebug("Skipping config refresh for {GameId}: no manifest in {InstallDirectory}", game.Id, game.InstallDirectory);
                return false;
            }

            var installedVersionId = game.InstalledVersionId
                ?? GameClient.GetInstalledVersionId(game.InstallDirectory!, game.Id);

            switch (ResolveRefreshTarget(game, installedVersionId))
            {
                case RefreshTarget.InstalledVersion:
                    Logger?.LogDebug("Refreshing config of {GameId} from its installed version {VersionId}", game.Id, installedVersionId);
                    await gameClient.RefreshManifestAndScriptsAsync(game.InstallDirectory!, game.Id, installedVersionId!.Value);
                    return true;

                case RefreshTarget.Latest:
                    Logger?.LogDebug("Refreshing config of {GameId} from the latest version", game.Id);
                    await gameClient.RefreshManifestAndScriptsAsync(game.InstallDirectory!, game.Id);
                    return true;

                default:
                    Logger?.LogDebug("Skipping config refresh for {GameId}: its installed version can't be identified", game.Id);
                    return false;
            }
        }

        internal enum RefreshTarget
        {
            None,
            InstalledVersion,
            Latest,
        }

        /// <summary>
        /// Which server config an install should be refreshed from: its installed version's when that's known;
        /// otherwise (installs from before versions were tracked) the latest's, but only when the install's
        /// version label says it's on the latest, so an older install never takes a newer version's config.
        /// </summary>
        internal static RefreshTarget ResolveRefreshTarget(Legacy.Game game, Guid? installedVersionId)
        {
            if (installedVersionId is Guid id && id != Guid.Empty)
                return RefreshTarget.InstalledVersion;

            if (game.LatestVersionId == null
                && !string.IsNullOrWhiteSpace(game.InstalledVersion)
                && game.InstalledVersion == game.LatestVersion)
                return RefreshTarget.Latest;

            return RefreshTarget.None;
        }

        public async Task ImportGameAsync(Guid gameId)
        {
            var manifest = await gameClient.GetManifestAsync(gameId);

            await ImportManifestsAsync([manifest], inLibrary: null);

            await SyncPlaySessionsAsync([gameId]);
        }

        private async Task SyncPlaySessionsAsync(IEnumerable<Guid> gameIds)
        {
            foreach (var gameId in gameIds)
            {
                try
                {
                    var remoteSessions = await playSessionClient.GetAsync(gameId);

                    if (remoteSessions != null)
                        await store.ImportServerSessionsAsync(gameId, remoteSessions);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Failed to sync play sessions for game {GameId}", gameId);
                }
            }
        }

        public async Task ImportToolAsync(Guid toolId)
        {
            var manifest = await toolClient.GetManifestAsync(toolId);

            if (manifest != null)
                await store.ImportToolAsync(manifest);
        }
    }
}
