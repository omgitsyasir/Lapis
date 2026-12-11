using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Discover;

/// <summary>
/// A browsable store catalog (Steam's, later others): shelves, search and a game's details. Read only; never
/// delivers files. Fails soft: an unreachable catalog returns empty shelves.
/// </summary>
public interface IDiscoverProvider
{
    /// <summary>Stable key (<c>steam</c>).</summary>
    string Key { get; }

    string DisplayName { get; }

    Task<IReadOnlyList<DiscoverShelf>> GetShelvesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiscoverItem>> SearchAsync(string query, CancellationToken cancellationToken = default);

    /// <summary>The game's full details (description, credits, screenshots, protection), or null when unknown.</summary>
    Task<DiscoverDetails?> GetDetailsAsync(CatalogKey key, CancellationToken cancellationToken = default);
}

public sealed record DiscoverShelf(string Title, IReadOnlyList<DiscoverItem> Items);

/// <param name="PosterUrl">2:3 cover.</param>
/// <param name="HeaderUrl">Landscape capsule (shown when there's no poster).</param>
public sealed record DiscoverItem(CatalogKey Key, string Title, string? PosterUrl, string? HeaderUrl = null);

/// <summary>What a store page shows; also what's cached into a record when the game joins the library.</summary>
public sealed record DiscoverDetails(
    CatalogKey Key,
    string Title,
    GameMetadata Metadata,
    IReadOnlyList<ArtworkImage> Artwork);
