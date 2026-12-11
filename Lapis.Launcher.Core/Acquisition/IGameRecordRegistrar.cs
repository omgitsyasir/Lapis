using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Acquisition;

/// <summary>What a transfer knows about a game before it moves a byte: enough to make or find its record.</summary>
/// <param name="Key">The catalog key (<c>steam:{appId}</c>, <c>gog:{id}</c>, <c>local:{slug}</c>).</param>
/// <param name="Source">Where the files come from; becomes the record's source binding.</param>
/// <param name="Metadata">What the catalog (Discover) says about the game, cached into the record at once.</param>
/// <param name="Artwork">Pictures to record for it (local files and/or URLs).</param>
public sealed record RecordSeed(
    CatalogKey Key,
    string Title,
    GameSource Source,
    GameMetadata? Metadata = null,
    IReadOnlyList<ArtworkImage>? Artwork = null);

/// <param name="Game">The record as it is now.</param>
/// <param name="Created">The call made the record (nothing held this key before).</param>
public sealed record EnsuredRecord(GameEntity Game, bool Created);

/// <param name="Directory">The base layer's folder.</param>
public sealed record InstallRegistration(string Directory, string? Version = null, string? ExecutablePath = null, DateTime? InstalledOn = null);

/// <param name="Applied">The state is now <paramref name="To"/>.</param>
public sealed record StateChange(bool Applied, GameState From, GameState To, string? Reason = null);

/// <param name="Provider">The overlay provider's key; the layer's name.</param>
/// <param name="TreeHash">The overlay's own hash (never the base's).</param>
public sealed record OverlayLayerRecord(string Provider, string Root, string? Version, string? TreeHash);

/// <summary>
/// What the transfer manager, the pipeline and the launcher write about a game in records.db. Everything they
/// do to a record goes through here, so the state machine (<see cref="GameStateTransitions"/>) is enforced in
/// one place and the manager and pipeline can be tested without a database.
/// </summary>
public interface IGameRecordRegistrar
{
    /// <summary>
    /// Finds the record that holds <paramref name="seed"/>'s key (now or as an alias) and binds the seed's source
    /// to it, or makes one. Record first: this happens before the first byte of a transfer.
    /// </summary>
    Task<EnsuredRecord> EnsureRecordAsync(RecordSeed seed, CancellationToken cancellationToken = default);

    /// <summary>Moves the record to <paramref name="state"/> if the state machine allows it; says why when not.</summary>
    Task<StateChange> SetStateAsync(Guid recordId, GameState state, string? detail = null, CancellationToken cancellationToken = default);

    /// <summary>Makes <paramref name="registration"/> the record's base layer and install. Doesn't change its state.</summary>
    Task RegisterInstallAsync(Guid recordId, InstallRegistration registration, CancellationToken cancellationToken = default);

    /// <summary>Records the primary executable (null to clear it).</summary>
    Task SetExecutableAsync(Guid recordId, string? executablePath, CancellationToken cancellationToken = default);

    /// <summary>Records the base layer's tree hash, if the base is still at <paramref name="root"/>.</summary>
    Task<bool> SetBaseTreeHashAsync(Guid recordId, string root, string treeHash, CancellationToken cancellationToken = default);

    /// <summary>Adds, updates or (null) removes the overlay layer <paramref name="provider"/> keeps on the record.</summary>
    Task SetOverlayLayerAsync(Guid recordId, string provider, OverlayLayerRecord? layer, CancellationToken cancellationToken = default);

    /// <summary>
    /// After a transfer that didn't finish: puts the record back to what it was without the transfer, which is
    /// <paramref name="restoreTo"/> when it names a resting state (<see cref="GameState.Installed"/>,
    /// <see cref="GameState.Staged"/>, <see cref="GameState.Broken"/>, <see cref="GameState.Available"/> or
    /// <see cref="GameState.Catalog"/>) and the record can still be in it, else <see cref="GameState.Staged"/> if it
    /// has a base layer, <see cref="GameState.Available"/> if a server offers it, else
    /// <see cref="GameState.Catalog"/>. Deletes the record when <paramref name="deleteIfEmpty"/> and nothing else
    /// holds it (no files, no server, no play history).
    /// </summary>
    Task<GameState> RevertAsync(Guid recordId, bool deleteIfEmpty, GameState? restoreTo = null, string? detail = null, CancellationToken cancellationToken = default);

    /// <summary>After a restart: records still <see cref="GameState.Transferring"/> become <see cref="GameState.Queued"/> (their jobs are interrupted).</summary>
    Task<int> RecoverInterruptedAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken = default);
}
