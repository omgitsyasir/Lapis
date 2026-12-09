using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Services;
using LANCommander.SDK.Abstractions;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Library;

/// <summary>A folder the scan matched, for the player to confirm.</summary>
public sealed record InstallScanCandidate(InstallFolderInfo Folder, InstallScanMatch Match);

/// <summary>
/// Settings → Games → Scan Install Directories: finds games already in the install directories (copied
/// over, installed by LapisPacker, or left by an earlier launcher) and, once the player confirms each,
/// adopts them without downloading: imports the game into the local library, writes its manifest and
/// scripts into the folder (as the latest version), marks it installed there and adds it to the library.
/// </summary>
public sealed class InstallScanService(IServiceProvider services, ILogger<InstallScanService> logger)
{
    /// <summary>The install directories' sub-folders that match a server game not installed here yet.</summary>
    public async Task<IReadOnlyList<InstallScanCandidate>> ScanAsync(CancellationToken cancellationToken = default)
    {
        var settings = services.GetRequiredService<ISettingsProvider>().CurrentValue;
        var server = settings.Authentication.ServerAddress;
        var roots = (settings.Games.InstallDirectories ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var remote = await services.GetRequiredService<GameClient>().GetAsync();
        var games = (remote ?? []).Where(g => g != null && g.Id != Guid.Empty)
            .Select(g => new ServerGameRef(g.Id, g.Title ?? "", g.DirectoryName,
                g.ExternalIds?.FirstOrDefault(e => string.Equals(e.Provider, "Steam", StringComparison.OrdinalIgnoreCase))?.ExternalId))
            .ToList();

        var installed = await GetInstalledAsync();
        var installedIds = installed.Select(g => g.Id).ToHashSet();
        var installedFolders = installed.Select(g => Normalize(g.Folder)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = games.Where(g => !installedIds.Contains(g.Id)).ToList();
        var matches = new List<(InstallFolderInfo, InstallScanMatch)>();

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var folder in SafeDirectories(root))
            {
                if (installedFolders.Contains(Normalize(folder)) || Path.GetFileName(folder).StartsWith('.'))
                    continue;

                var info = ReadFolder(folder);
                var preferred = LapisPackerState.TryRead(folder)?.GameIdFor(server);

                if (InstallScanMatcher.Match(info, available, preferred) is { } match)
                    matches.Add((info, match));
            }
        }

        logger.LogInformation("[Library] Install scan of {Count} director(ies) found {Matches} game(s)", roots.Count, matches.Count);

        return InstallScanMatcher.Distinct(matches).Select(m => new InstallScanCandidate(m.Folder, m.Match)).ToList();
    }

    /// <summary>What the scan reads from a folder: LapisPacker's files and any earlier install's manifest folders.</summary>
    public static InstallFolderInfo ReadFolder(string folder)
    {
        var state = LapisPackerState.TryRead(folder);
        var manifest = LapisPackerManifest.TryRead(folder);
        var earlier = new List<Guid>();

        try
        {
            var metadata = Path.Combine(folder, ".lancommander");

            if (Directory.Exists(metadata))
            {
                foreach (var directory in Directory.EnumerateDirectories(metadata))
                {
                    if (Guid.TryParse(Path.GetFileName(directory), out var id) && id != Guid.Empty)
                        earlier.Add(id);
                }
            }
        }
        catch
        {
            // Unreadable: no earlier install
        }

        return new InstallFolderInfo(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)),
            state?.GameIds.Values.Distinct().ToList() ?? [], earlier, manifest?.AppId, manifest?.Title);
    }

    /// <summary>Adopts a confirmed folder; returns null when it worked, else why not.</summary>
    public async Task<string?> AdoptAsync(InstallScanCandidate candidate, CancellationToken cancellationToken = default)
    {
        var gameId = candidate.Match.Game.Id;
        var folder = candidate.Folder.Path;

        try
        {
            using (var scope = services.CreateScope())
            {
                var provider = scope.ServiceProvider;
                var gameService = provider.GetRequiredService<LANCommander.Launcher.Services.GameService>();

                if (await gameService.GetAsync(gameId) == null)
                    await provider.GetRequiredService<LANCommander.Launcher.Services.ImportService>().ImportGameAsync(gameId);

                var local = await gameService.GetAsync(gameId);

                if (local == null)
                    return "The game couldn't be added to the local library.";

                // The folder is taken as the latest version: its manifest and scripts are written for that version
                var client = provider.GetRequiredService<GameClient>();

                if (local.LatestVersionId is Guid versionId)
                    await client.RefreshManifestAndScriptsAsync(folder, gameId, versionId);
                else
                    await client.RefreshManifestAndScriptsAsync(folder, gameId);

                local.Installed = true;
                local.InstallDirectory = folder;
                local.InstalledOn ??= DateTime.Now;
                local.InstalledVersionId = GameClient.GetInstalledVersionId(folder, gameId) ?? local.LatestVersionId;
                local.InstalledVersion = local.LatestVersion ?? local.InstalledVersion;

                await gameService.UpdateAsync(local);

                var library = provider.GetRequiredService<LANCommander.Launcher.Services.LibraryService>();

                if (!await library.IsInLibraryAsync(gameId))
                    await library.AddToLibraryAsync(gameId);
            }

            // The library the shell shows lives in the root scope; reload it from the database
            if (services.GetService<LANCommander.Launcher.Services.LibraryService>() is { } shown)
                await shown.RefreshItemsAsync(forcePersistent: true);

            logger.LogInformation("[Library] Adopted {Title} ({GameId}) installed at {Folder}", candidate.Match.Game.Title, gameId, folder);

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[Library] Couldn't adopt {Folder} as {GameId}", folder, gameId);
            return ex.Message;
        }
    }

    private async Task<List<(Guid Id, string Folder)>> GetInstalledAsync()
    {
        try
        {
            using var scope = services.CreateScope();
            var all = await scope.ServiceProvider.GetRequiredService<LANCommander.Launcher.Services.GameService>().GetAsync();

            return all.Where(g => g.Installed && !string.IsNullOrWhiteSpace(g.InstallDirectory))
                .Select(g => (g.Id, g.InstallDirectory!)).ToList();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[Library] Couldn't read the installed games");
            return [];
        }
    }

    private IEnumerable<string> SafeDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root).ToList() : [];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Library] Couldn't read install directory {Root}", root);
            return [];
        }
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return path.TrimEnd('/', '\\');
        }
    }
}
