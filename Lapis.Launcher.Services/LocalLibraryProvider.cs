using Lapis.Launcher.Services.Catalog;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Models;

namespace Lapis.Launcher.Services;

/// <summary>
/// The local library for scripts (<c>Get-LocalGame</c>): every game in <c>records.db</c>, server games and games
/// from this computer's folders alike, by their launcher ids.
/// </summary>
public class LocalLibraryProvider(LauncherGameStore store) : ILocalLibraryProvider
{
    public async Task<IReadOnlyList<LocalGame>> GetGamesAsync(CancellationToken cancellationToken = default)
    {
        var games = await store.ListAsync(cancellationToken: cancellationToken);

        return games
            .OrderBy(g => g.SortTitle ?? g.Title, StringComparer.Ordinal)
            .Select(g => new LocalGame
            {
                Id = g.Id,
                Title = g.Title,
                SortTitle = g.SortTitle,
                Type = g.Type,
                BaseGameId = g.BaseGameId,
                Installed = g.Installed,
                InstallDirectory = g.InstallDirectory,
                InstalledVersion = g.InstalledVersion,
                InstalledVersionId = g.InstalledVersionId,
                InstalledOn = g.InstalledOn,
                LatestVersion = g.LatestVersion,
            })
            .ToList();
    }
}
