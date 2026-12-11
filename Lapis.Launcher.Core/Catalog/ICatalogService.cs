namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// The library and every catalog page read games here, as <see cref="GameEntity"/>s built from records.db merged
/// with providers. One routing rule: every card, link and <c>lapis://game/</c> resolves through
/// <see cref="ResolveAsync"/>, so a key with a record opens that record's page in its local state.
/// </summary>
public interface ICatalogService
{
    /// <summary>The games in the library (records not hidden), sorted by sort title.</summary>
    Task<IReadOnlyList<GameEntity>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>A game by its record id.</summary>
    Task<GameEntity?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The record that holds <paramref name="key"/> (now or as an alias), if any.</summary>
    Task<GameEntity?> ResolveAsync(CatalogKey key, CancellationToken cancellationToken = default);

    /// <summary>The record a source's game is bound to (a server game's id, a folder's key), if any.</summary>
    Task<GameEntity?> FindBySourceAsync(string driverKey, string scope, string externalKey, CancellationToken cancellationToken = default);

    /// <summary>What <paramref name="game"/> can do given what's reachable now.</summary>
    GameCapabilities CapabilitiesOf(GameEntity game);

    /// <summary>Raised after records change (a sync, an install, cached metadata), on any thread.</summary>
    event EventHandler? Changed;
}

/// <summary>Stores what's known about a game locally so its page never opens blank.</summary>
public interface IGameMetadataStore
{
    /// <summary>
    /// Merges <paramref name="metadata"/> into the record's (filling gaps, or replacing when
    /// <paramref name="replace"/>) and records <paramref name="artwork"/>'s local files. False when there's no
    /// such record.
    /// </summary>
    Task<bool> SaveAsync(Guid recordId, GameMetadata metadata, IReadOnlyList<ArtworkImage> artwork, bool replace = false, CancellationToken cancellationToken = default);

    Task<GameMetadata?> GetMetadataAsync(Guid recordId, CancellationToken cancellationToken = default);

    Task<ArtworkSet> GetArtworkAsync(Guid recordId, CancellationToken cancellationToken = default);
}
