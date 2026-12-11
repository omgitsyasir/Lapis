using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Discover;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CoreItem = Lapis.Launcher.Core.Discover.DiscoverItem;
using CoreShelf = Lapis.Launcher.Core.Discover.DiscoverShelf;

namespace Lapis.Launcher.Drivers.Steam;

/// <summary>
/// Steam's store as Core's <see cref="IDiscoverProvider"/>: shelves, games-only search and a game's details
/// (as cacheable metadata and artwork URLs). Reads only; every call is the <see cref="SteamStore"/>'s, so the
/// cache and the fail-soft behaviour (an unreachable Steam is an empty shelf) are unchanged.
/// </summary>
public sealed class SteamDiscoverProvider(SteamStore store) : IDiscoverProvider
{
    public const string ProviderKey = "steam";

    public string Key => ProviderKey;

    public string DisplayName => "Steam";

    public async Task<IReadOnlyList<CoreShelf>> GetShelvesAsync(CancellationToken cancellationToken = default)
        => (await store.FeaturedAsync(cancellationToken)).Select(s => new CoreShelf(s.Title, s.Items.Select(ToItem).ToList())).ToList();

    public async Task<IReadOnlyList<CoreItem>> SearchAsync(string query, CancellationToken cancellationToken = default)
        => (await store.SearchAsync(query, cancellationToken)).Select(ToItem).ToList();

    public async Task<DiscoverDetails?> GetDetailsAsync(CatalogKey key, CancellationToken cancellationToken = default)
    {
        if (!key.TryGetSteamAppId(out var appId) || appId > int.MaxValue || await store.DetailsAsync((int)appId, cancellationToken) is not { } details)
            return null;

        var id = (int)appId;
        var artwork = new List<ArtworkImage>
        {
            new(ArtworkKind.Poster, null, SteamArt.Cover(id)),
            new(ArtworkKind.Hero, null, SteamArt.Hero(id)),
            new(ArtworkKind.Logo, null, SteamArt.Logo(id)),
            new(ArtworkKind.Header, null, details.HeaderImage ?? SteamArt.Header(id)),
        };

        artwork.AddRange(details.Screenshots.Select((url, i) => new ArtworkImage(ArtworkKind.Screenshot, null, url, i)));

        return new DiscoverDetails(key, details.Name, SteamMetadata.From(details, DateTime.UtcNow), artwork);
    }

    private static CoreItem ToItem(DiscoverItem item)
        => new(CatalogKey.ForSteam(item.AppId), item.Name, item.CoverUrl, item.HeaderUrl);
}

public static class SteamRegistration
{
    /// <summary>The store client and its Discover provider (the caller registers an <c>IHttpClientFactory</c>).</summary>
    public static IServiceCollection AddLapisSteamDriver(this IServiceCollection services)
    {
        services.TryAddSingleton<SteamStore>();
        services.TryAddSingleton<SteamDiscoverProvider>();
        services.AddSingleton<IDiscoverProvider>(sp => sp.GetRequiredService<SteamDiscoverProvider>());
        return services;
    }
}
