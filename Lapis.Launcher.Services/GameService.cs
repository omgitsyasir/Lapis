using Lapis.Launcher.Legacy;
using Lapis.Launcher.Models;
using Lapis.Launcher.Services.Catalog;
using Lapis.Launcher.Services.Extensions;
using Lapis.SDK;
using Lapis.SDK.Enums;
using Lapis.SDK.Extensions;
using Lapis.SDK.Helpers;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using Lapis.SDK.Services;

namespace Lapis.Launcher.Services
{
    /// <summary>
    /// The launcher's games (installs, options, uninstall and play), kept in <c>records.db</c> through
    /// <see cref="LauncherGameStore"/>. Games are DTOs: change one and save it with <see cref="UpdateAsync"/>.
    /// </summary>
    public class GameService(
        LauncherGameStore store,
        ILogger<GameService> logger,
        AuthenticationService authenticationService,
        PlaySessionService playSessionService,
        ProfileClient profileClient,
        GameClient gameClient,
        ToolService toolService,
        ToolClient toolClient,
        IConnectionClient connectionClient,
        IPluginEventBus pluginEventBus,
        IServiceProvider serviceProvider) : BaseService(logger)
    {
        public Dictionary<Guid, Process> RunningProcesses = new Dictionary<Guid, Process>();

        /// <summary>A game by id (the active server's game id, else a record id), with its addons.</summary>
        public Task<Game?> GetAsync(Guid id) => store.GetAsync(id);

        /// <summary>Every game that <paramref name="predicate"/> keeps.</summary>
        public Task<List<Game>> ListAsync(Func<Game, bool>? predicate = null) => store.ListAsync(predicate);

        /// <summary>Saves the game's install and the player's choices for it, and its loaded addons'.</summary>
        public async Task<Game> UpdateAsync(Game game)
        {
            await store.SaveInstallAsync(game);

            return game;
        }

        /// <summary>The game as stored now; null if it's gone.</summary>
        public Task<Game?> ReloadAsync(Game game) => store.GetAsync(game.Id);

        /// <summary>Fills <see cref="Game.DependentGames"/> (its addons) when they weren't loaded.</summary>
        public async Task LoadDependentGamesAsync(Game game)
        {
            if (game.DependentGames is { Count: > 0 } || !game.FromServer)
                return;

            var loaded = await store.GetAsync(game.Id);

            game.DependentGames = loaded?.DependentGames ?? [];
        }

        /// <summary>Loads a game along with everything the detail view renders.</summary>
        public Task<Game?> GetWithDetailsAsync(Guid id) => store.GetAsync(id);

        public async Task<SDK.Models.Game?> GetDetailsAsync(Guid id, bool offline)
        {
            var localGame = await GetWithDetailsAsync(id);

            if (offline || (localGame?.Installed ?? false))
                return localGame?.ToSdkGame();

            try
            {
                var game = await gameClient.GetAsync(id);

                if (game != null)
                    return game;

                Logger.LogWarning("Server returned no game {GameId}; falling back to the local database", id);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to fetch game {GameId} from the server; falling back to the local database", id);
            }

            return localGame?.ToSdkGame();
        }

        public delegate Task OnUninstallCompleteHandler(Game game);
        public event OnUninstallCompleteHandler OnUninstallComplete;

        public delegate Task OnUninstallHandler(Game game);
        public event OnUninstallHandler OnUninstall;

        public async Task UninstallAsync(Game game)
        {
            using (var operation = Logger.BeginOperation("Uninstalling game {GameTitle} ({GameId})", game.Title, game.Id))
            {
                try
                {
                    OnUninstall?.Invoke(game);
                    await pluginEventBus.PublishAsync(new GameUninstallingEvent(game.Id, game.InstallDirectory));

                    var installService = serviceProvider.GetService<InstallService>();
                    installService?.ClearCompleted(game.Id);

                    // Fail rather than mark the game uninstalled when its files are in use, so the
                    // user sees why and can retry once they're released
                    await gameClient.UninstallAsync(game.InstallDirectory, game.Id, failIfFilesRemain: true);

                    // Only addons that are extracted into the base game's install directory and
                    // aren't shown in the library may clean up orphaned base game files. Addons
                    // shown in the library keep an independent lifecycle, so uninstalling them
                    // must leave the base game installed.
                    if (game.BaseGameId.HasValue && game.Type != GameType.MainGame && game.InstallTo == GameInstallLocation.BaseGameDirectory && !game.ShowInLibrary)
                    {
                        var libraryService = serviceProvider.GetService<LibraryService>();
                        var isInstalled = await libraryService!.IsInstalledAsync(game.BaseGameId.Value);

                        if (!isInstalled)
                        {
                            var baseGame = await GetAsync(game.BaseGameId.Value);

                            await gameClient.UninstallAsync(game.InstallDirectory, baseGame?.Id ?? game.BaseGameId.Value);

                            if (baseGame != null)
                            {
                                ClearGameState(baseGame, skipAddons: true);
                                baseGame.DependentGames = [];
                                await UpdateAsync(baseGame);
                            }
                        }
                    }

                    // Uninstall any tools that were installed for this game. Tools are installed
                    // into the game's own directory and tracked per game, so uninstalling this
                    // game only removes its copy and leaves the tool intact for other games that
                    // share it. This must run before ClearGameState clears the install directory.
                    var installedTools = await toolService.GetInstalledToolsForGameAsync(game.Id);

                    foreach (var gameTool in installedTools)
                    {
                        try
                        {
                            await toolClient.UninstallAsync(game.InstallDirectory, gameTool.ToolId);

                            await toolService.SetToolUninstalledAsync(game.Id, gameTool.ToolId);
                        }
                        catch (Exception ex)
                        {
                            Logger?.LogError(ex, "Could not uninstall tool {ToolId} from game {GameId}", gameTool.ToolId, game.Id);
                        }
                    }

                    ClearGameState(game);
                    await UpdateAsync(game);

                    OnUninstallComplete?.Invoke(game);
                    await pluginEventBus.PublishAsync(new GameUninstalledEvent(game.Id));

                    operation.Complete();
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "Game {GameTitle} ({GameId}) could not be uninstalled", game.Title, game.Id);

                    throw;
                }
            }
        }

        public async Task Run(Game game, SDK.Models.Manifest.Action action)
        {
            Guid userId;
            string alias = null;

            if (connectionClient.IsConnected())
            {
                var profile = await profileClient.GetAsync();

                userId = profile.Id;
                alias = String.IsNullOrWhiteSpace(profile.Alias) ? profile.UserName : profile.Alias;
            }
            else
            {
                userId = authenticationService.GetUserId();
            }

            // A server's Connect or Join action names the server, which ties the session to it for
            // match statistics
            Guid? serverId = SDK.Enums.ActionTypes.TryGetServerId(action, out var actionServerId) ? actionServerId : null;

            try
            {
                var latestSession = await playSessionService.GetLatestSession(game.Id, userId);

                await playSessionService.StartSession(game.Id, userId, serverId, alias);

                var writtenOptions = await WriteOptionsToManifestAsync(game);

                await gameClient.RunAsync(game.InstallDirectory, game.Id, action, latestSession?.End);

                await ReadOptionsFromManifestAsync(game, writtenOptions);
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "Game failed to run");
                throw;
            }
            finally
            {
                await playSessionService.EndSession(game.Id, userId);
            }
        }

        /// <summary>
        /// The option schema that applies to a game: an installed game's comes from its on-disk manifest,
        /// which describes the version it's on; otherwise the latest version's, from the library.
        /// </summary>
        public static string? GetOptionSchema(Game game)
        {
            if (game.Installed && !string.IsNullOrWhiteSpace(game.InstallDirectory))
            {
                try
                {
                    var manifest = ManifestHelper.Read<SDK.Models.Manifest.Game>(game.InstallDirectory, game.Id);

                    if (manifest != null)
                        return manifest.OptionSchema;
                }
                catch
                {
                    // An unreadable manifest falls back to the library's schema
                }
            }

            return game.OptionSchema;
        }

        /// <summary>
        /// Persists the user's locally-chosen option values into the on-disk game manifest: the game's own
        /// options, so before-start scripts can read them via the <c>Get-GameOptions</c> cmdlet, and their
        /// redistributable option values, which the SDK and the Interposer starter apply over the server's.
        /// Both are stored per-game in the launcher database (never on the server), so the manifest must be
        /// updated immediately before launch. Returns the game options it wrote, or null when it left them alone,
        /// so <see cref="ReadOptionsFromManifestAsync"/> can tell what scripts changed during the run.
        /// </summary>
        private async Task<Dictionary<string, string>?> WriteOptionsToManifestAsync(Game game)
        {
            if (string.IsNullOrWhiteSpace(game.InstallDirectory))
                return null;

            var hasOptionSchema = !string.IsNullOrWhiteSpace(GetOptionSchema(game));
            var redistributableOptions = RedistributableOptionValues.Parse(game.RedistributableOptions);

            try
            {
                var manifest = await ManifestHelper.ReadAsync<SDK.Models.Manifest.Game>(game.InstallDirectory, game.Id);

                if (manifest == null)
                    return null;

                // Nothing to write, and nothing stale to clear: leave the file alone
                if (!hasOptionSchema && redistributableOptions.Count == 0 && (manifest.RedistributableOptions?.Count ?? 0) == 0)
                    return null;

                Dictionary<string, string>? options = null;

                if (hasOptionSchema)
                {
                    options = ParseOptions(game.Options);

                    manifest.Options = new Dictionary<string, string>(options);
                }

                manifest.RedistributableOptions = redistributableOptions;

                await ManifestHelper.WriteAsync(manifest, game.InstallDirectory);

                return options;
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "Could not write game options to manifest for {GameTitle} ({GameId})", game.Title, game.Id);

                return null;
            }
        }

        /// <summary>
        /// Copies game option values that scripts changed during the run (via <c>Update-GameOptions</c>, usually
        /// from an After Stop script that read them out of the game's own config) back into the player's stored
        /// options. Only the keys that differ from what was written before launch are applied, so a value the
        /// player changed in the launcher while the game was running survives unless a script set the same key.
        /// </summary>
        private async Task ReadOptionsFromManifestAsync(Game game, Dictionary<string, string>? writtenOptions)
        {
            // The options weren't written before launch, so there's no baseline to compare against
            if (writtenOptions == null || string.IsNullOrWhiteSpace(game.InstallDirectory))
                return;

            try
            {
                var manifest = await ManifestHelper.ReadAsync<SDK.Models.Manifest.Game>(game.InstallDirectory, game.Id);

                if (manifest == null || string.IsNullOrWhiteSpace(manifest.OptionSchema))
                    return;

                var manifestOptions = manifest.Options ?? new Dictionary<string, string>();

                var changed = manifestOptions
                    .Where(kvp => !writtenOptions.TryGetValue(kvp.Key, out var written) || written != kvp.Value)
                    .ToList();

                var removed = writtenOptions.Keys
                    .Where(key => !manifestOptions.ContainsKey(key))
                    .ToList();

                if (changed.Count == 0 && removed.Count == 0)
                    return;

                // Start from what's stored now rather than this instance, which may predate an edit the player
                // saved from the launcher while the game was running
                var storedOptions = await store.GetOptionsAsync(game.Id);

                var options = ParseOptions(storedOptions ?? game.Options);

                foreach (var kvp in changed)
                    options[kvp.Key] = kvp.Value;

                foreach (var key in removed)
                    options.Remove(key);

                game.Options = System.Text.Json.JsonSerializer.Serialize(options);

                await UpdateAsync(game);

                Logger?.LogInformation("Updated {Count} game option(s) for {GameTitle} ({GameId}) from scripts", changed.Count + removed.Count, game.Title, game.Id);
            }
            catch (Exception ex)
            {
                Logger?.LogError(ex, "Could not read game options back from manifest for {GameTitle} ({GameId})", game.Title, game.Id);
            }
        }

        private static Dictionary<string, string> ParseOptions(string? optionsJson)
        {
            if (string.IsNullOrWhiteSpace(optionsJson))
                return new Dictionary<string, string>();

            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(optionsJson) ?? new Dictionary<string, string>();
        }

        protected void ClearGameState(Game game, bool skipAddons = false)
        {
            if (game == null)
                return;

            game.InstallDirectory = null;
            game.Installed = false;
            game.InstalledOn = null;
            game.InstalledVersion = null;
            game.InstalledVersionId = null;

            // Freezing pins an installed version; a fresh install starts on the latest again
            game.AutoUpdate = true;

            if (!skipAddons)
            {
                foreach (var addon in (game.DependentGames ?? []))
                {
                    ClearGameState(addon);
                }
            }
        }
    }
}