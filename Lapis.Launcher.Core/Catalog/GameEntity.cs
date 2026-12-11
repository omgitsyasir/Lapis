namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// The one shape every page binds to, whatever the game's sources: built by <see cref="ICatalogService"/> from
/// records.db merged with providers. Pages never read a source or a driver directly.
/// </summary>
public sealed record GameEntity
{
    /// <summary>The record's id when there's a record (immutable); otherwise a stable id for the catalog item.</summary>
    public Guid Id { get; init; }

    public CatalogKey CatalogKey { get; init; }

    public string Title { get; init; } = "";
    public string? SortTitle { get; init; }

    public GameState State { get; init; } = GameState.Catalog;

    /// <summary>Why it's <see cref="GameState.Staged"/> (what needs setting up) or <see cref="GameState.Broken"/>.</summary>
    public string? StateDetail { get; init; }

    public IReadOnlyList<GameSource> Sources { get; init; } = [];

    public GameMetadata Metadata { get; init; } = GameMetadata.Empty;
    public ArtworkSet Artwork { get; init; } = ArtworkSet.Empty;

    public InstallInfo? Install { get; init; }
    public PlayStats Play { get; init; } = PlayStats.None;
    public AchievementSummary? Achievements { get; init; }

    /// <summary>Whether a record holds this game (false for a store page that isn't in the library).</summary>
    public bool HasRecord { get; init; }

    /// <summary>Hidden from the library (an addon that installs into its base game, say).</summary>
    public bool Hidden { get; init; }

    public string DisplaySortTitle => string.IsNullOrWhiteSpace(SortTitle) ? Title : SortTitle!;

    public GameSource? SourceOf(GameSourceKind kind) => Sources.FirstOrDefault(s => s.Kind == kind);

    public bool HasSource(GameSourceKind kind) => Sources.Any(s => s.Kind == kind);

    /// <summary>The server game this is bound to on the server <paramref name="serverKey"/>, if any.</summary>
    public GameSource? ServerSource(string? serverKey)
        => serverKey == null ? null : Sources.FirstOrDefault(s => s.Kind == GameSourceKind.Server && string.Equals(s.Scope, serverKey, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Directory">The base layer's folder.</param>
/// <param name="TreeHash"><c>tree:blake3:{hex}</c> of the base layer, when hashed.</param>
public sealed record InstallInfo(
    string Directory,
    string? Version = null,
    DateTime? InstalledOn = null,
    string? TreeHash = null,
    string? ExecutablePath = null);

public sealed record PlayStats(long PlaytimeSeconds, DateTime? LastPlayedOn, int SessionCount, DateTime? FirstPlayedOn = null)
{
    public static readonly PlayStats None = new(0, null, 0);

    public TimeSpan Playtime => TimeSpan.FromSeconds(PlaytimeSeconds);
}

public sealed record AchievementSummary(int Unlocked, int Total);
