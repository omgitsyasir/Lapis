using LANCommander.SDK.Enums;
using LANCommander.SDK.Models.Manifest;
using LANCommander.Server.Plugins;

namespace LANCommander.Server.Custom.Steam;

/// <summary>
/// Steam as a metadata source in the game lookup (General, Lookup, and Add Game), beside IGDB and
/// PCGamingWiki. Registered through upstream's <see cref="IMetadataProviderExtension"/>, so it's listed
/// like a plugin's source. Searches the store by title, or takes a Steam AppID (or store URL) directly.
/// Media is offered separately by the lookup's Steam media rows and the Steam media search.
/// </summary>
public sealed class SteamMetadataProvider(SteamStoreClient store, ILogger<SteamMetadataProvider> logger) : IMetadataProviderExtension
{
    public const string ProviderName = "Steam";

    /// <summary>Steam store category ids that mean a mode of play.</summary>
    const int CategoryMultiplayer = 1, CategorySingleplayer = 2, CategoryCoop = 9, CategoryLocalSharedSplitScreen = 24,
        CategoryOnlinePvp = 36, CategoryLocalPvp = 37, CategoryOnlineCoop = 38, CategoryLocalCoop = 39, CategoryLanPvp = 47, CategoryLanCoop = 48;

    public string Name => ProviderName;

    public async Task<MetadataSearchPage> SearchGamesAsync(string input, string? subProvider, int limit, int offset, CancellationToken cancellationToken)
    {
        if (SteamStoreClient.ParseAppId(input) is { } appId)
        {
            var game = offset == 0 ? await GetGameAsync(appId, cancellationToken) : null;

            return new MetadataSearchPage(game == null ? [] : [new MetadataGame(appId, game)], false, limit, offset);
        }

        // The store search returns one page of up to ~10-50 hits and has no paging of its own
        var hits = await store.SearchAsync(input, cancellationToken);

        var page = hits.Skip(offset).Take(limit).Select(hit => new MetadataGame(hit.AppId, new Game
        {
            Title = hit.Name,
            Platforms = PlatformsOf(hit.Windows, hit.Mac, hit.Linux),
            ExternalIds = [new GameExternalId { Provider = ProviderName, ExternalId = hit.AppId }],
        })).ToList();

        // Fill release dates and developers for the shown page; the store search has neither
        await Parallel.ForEachAsync(page, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (result, ct) =>
        {
            try
            {
                if (await store.GetAppDetailsAsync(result.Id, ct) is { } details)
                {
                    result.Data.ReleasedOn = SteamStoreImporter.ParseReleaseDate(details.ReleaseDate?.Date) ?? default;
                    result.Data.Developers = Companies(details.Developers);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not read Steam details for app {AppId}", result.Id);
            }
        });

        return new MetadataSearchPage(page, hits.Count > offset + limit, limit, offset);
    }

    public async Task<Game?> GetGameAsync(string gameId, CancellationToken cancellationToken)
    {
        var appId = SteamStoreClient.ParseAppId(gameId);

        if (appId == null || await store.GetAppDetailsAsync(appId, cancellationToken) is not { } details)
            return null;

        var categories = details.Categories?.Select(c => c.Id).ToHashSet() ?? [];

        return new Game
        {
            Title = details.Name?.Trim() ?? appId,
            Description = SteamStoreImporter.Describe(details),
            ReleasedOn = SteamStoreImporter.ParseReleaseDate(details.ReleaseDate?.Date) ?? default,
            // Steam lists Single-player for nearly every single-player game; without categories, assume one
            Singleplayer = categories.Count == 0 || categories.Contains(CategorySingleplayer),
            MultiplayerModes = MultiplayerModesOf(categories),
            Developers = Companies(details.Developers),
            Publishers = Companies(details.Publishers),
            Genres = (details.Genres ?? []).Select(g => g.Description?.Trim()).Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new Genre { Name = n! }).ToList(),
            // appdetails has no user tags; its feature categories (Controller support, Steam Cloud, ...) stand in
            Tags = (details.Categories ?? []).Select(c => c.Description?.Trim()).Where(n => !string.IsNullOrEmpty(n) && n!.Length <= 255)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new Tag { Name = n! }).ToList(),
            Platforms = PlatformsOf(details.Platforms?.Windows ?? false, details.Platforms?.Mac ?? false, details.Platforms?.Linux ?? false),
            ExternalIds = [new GameExternalId { Provider = ProviderName, ExternalId = appId }],
        };
    }

    public async Task<MetadataGame?> ResolveByExternalIdAsync(string provider, string externalId, CancellationToken cancellationToken)
    {
        if (!string.Equals(provider, ProviderName, StringComparison.OrdinalIgnoreCase) || SteamStoreClient.ParseAppId(externalId) is not { } appId)
            return null;

        var game = await GetGameAsync(appId, cancellationToken);

        return game == null ? null : new MetadataGame(appId, game);
    }

    static List<Company> Companies(IEnumerable<string>? names) =>
        (names ?? []).Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n) && n!.Length <= 255)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new Company { Name = n! }).ToList();

    static List<Platform> PlatformsOf(bool windows, bool mac, bool linux)
    {
        var platforms = new List<Platform>();

        if (windows) platforms.Add(new Platform { Name = "PC (Microsoft Windows)" });
        if (mac) platforms.Add(new Platform { Name = "Mac" });
        if (linux) platforms.Add(new Platform { Name = "Linux" });

        return platforms;
    }

    static List<MultiplayerMode> MultiplayerModesOf(HashSet<int> categories)
    {
        var modes = new List<MultiplayerMode>();

        if (categories.Overlaps([CategoryOnlinePvp, CategoryOnlineCoop]) || (categories.Contains(CategoryMultiplayer) && !categories.Overlaps([CategoryLocalPvp, CategoryLocalCoop, CategoryLocalSharedSplitScreen, CategoryLanPvp, CategoryLanCoop])))
            modes.Add(new MultiplayerMode { Type = MultiplayerType.Online, Description = categories.Contains(CategoryOnlineCoop) ? "Online co-op" : "Online multiplayer", MinPlayers = 2, MaxPlayers = 2 });

        if (categories.Overlaps([CategoryLanPvp, CategoryLanCoop]))
            modes.Add(new MultiplayerMode { Type = MultiplayerType.LAN, NetworkProtocol = NetworkProtocol.TCPIP, Description = categories.Contains(CategoryLanCoop) ? "LAN co-op" : "LAN multiplayer", MinPlayers = 2, MaxPlayers = 2 });

        if (categories.Overlaps([CategoryLocalPvp, CategoryLocalCoop, CategoryLocalSharedSplitScreen]))
            modes.Add(new MultiplayerMode { Type = MultiplayerType.Local, Description = categories.Contains(CategoryLocalCoop) ? "Local co-op" : "Shared/split screen", MinPlayers = 2, MaxPlayers = 2 });

        if (modes.Count == 0 && categories.Contains(CategoryCoop))
            modes.Add(new MultiplayerMode { Type = MultiplayerType.Online, Description = "Co-op", MinPlayers = 2, MaxPlayers = 2 });

        return modes;
    }
}
