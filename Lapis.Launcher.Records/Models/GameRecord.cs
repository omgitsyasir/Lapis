using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Lapis.Launcher.Core.Saves;

namespace Lapis.Launcher.Records.Models;

/// <summary>
/// Lapis's own record of a game, independent of any one source: its identity, where it comes from
/// (<see cref="SourceBindings"/>), what's on disk (<see cref="Layers"/>: one base and its overlays), where its
/// saves and configs live, and profiles kept as versioned JSON. Keyed by <see cref="Id"/>, which never
/// changes; <see cref="CanonicalId"/> may (see <see cref="GameIdentity"/>).
/// </summary>
[Table("GameRecords")]
public class GameRecord
{
    /// <summary>The schema version of this record's shape; bumped when the JSON profiles change meaning.</summary>
    public const int CurrentSchemaVersion = 1;

    [Key]
    public Guid Id { get; set; }

    /// <summary><c>steam:{AppID}</c>, <c>gog:{id}</c> or <c>local:{slug}</c>; unique across records and aliases.</summary>
    [MaxLength(GameIdentity.MaxLength)]
    public string CanonicalId { get; set; } = "";

    [MaxLength(512)]
    public string Title { get; set; } = "";

    [MaxLength(512)]
    public string? SortTitle { get; set; }

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTime CreatedOn { get; set; }
    public DateTime UpdatedOn { get; set; }

    /// <summary>JSON column.</summary>
    public MultiplayerProfile? MultiplayerProfile { get; set; }

    /// <summary>JSON column.</summary>
    public ProgressionState? ProgressionState { get; set; }

    /// <summary>JSON column: what the record was adopted from, if it came from <c>LANCommander.db</c>.</summary>
    public LegacyImportProfile? LegacyImportProfile { get; set; }

    /// <summary>JSON column: how the game's saves sync; null for the launcher's default.</summary>
    public SaveSyncPolicy? SaveSyncPolicy { get; set; }

    /// <summary>
    /// Kept out of the library: an addon that installs into its base game's folder (it has a record so its
    /// install state and metadata live here, but it's shown with its base game).
    /// </summary>
    public bool Hidden { get; set; }

    public virtual ICollection<GameIdentityAlias> Aliases { get; set; } = new List<GameIdentityAlias>();
    public virtual ICollection<SourceBinding> SourceBindings { get; set; } = new List<SourceBinding>();
    public virtual ICollection<GameLayer> Layers { get; set; } = new List<GameLayer>();
    public virtual ICollection<GameSavePath> SavePaths { get; set; } = new List<GameSavePath>();
    public virtual ICollection<GameConfigPath> ConfigPaths { get; set; } = new List<GameConfigPath>();

    /// <summary>What a game page shows about it (description, credits, taxonomy, protection); one row or none.</summary>
    public virtual GameMetadataEntry? Metadata { get; set; }

    /// <summary>Its install on this computer, from any source; one row or none.</summary>
    public virtual GameInstallation? Installation { get; set; }

    public virtual ICollection<GameArtwork> Artwork { get; set; } = new List<GameArtwork>();

    /// <summary>What each server says about the game (version, type, tools...): one per server it's on.</summary>
    public virtual ICollection<ServerCatalogEntry> ServerEntries { get; set; } = new List<ServerCatalogEntry>();

    [NotMapped]
    public GameIdentity Identity => GameIdentity.Parse(CanonicalId);

    /// <summary>The game's own files, if installed. At most one per record.</summary>
    [NotMapped]
    public GameLayer? BaseLayer => Layers.FirstOrDefault(l => l.Kind == GameLayerKind.Base);

    /// <summary>Layers applied over the base, in order.</summary>
    [NotMapped]
    public IEnumerable<GameLayer> OverlayLayers => Layers.Where(l => l.Kind == GameLayerKind.Overlay).OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.Ordinal);
}

/// <summary>A canonical id a record used to have; looked up like its current one, and never reused.</summary>
[Table("GameIdentityAliases")]
public class GameIdentityAlias
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    [MaxLength(GameIdentity.MaxLength)]
    public string CanonicalId { get; set; } = "";

    public DateTime RecordedOn { get; set; }
}

/// <summary>
/// One place a game comes from: a server's game, a store's product, a local folder. Unique by
/// (<see cref="Provider"/>, <see cref="Scope"/>, <see cref="ExternalKey"/>), so finding a source's game finds
/// its record however its canonical id has changed.
/// </summary>
[Table("SourceBindings")]
public class SourceBinding
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    /// <summary>See <see cref="SourceProviders"/>.</summary>
    [MaxLength(64)]
    public string Provider { get; set; } = "";

    /// <summary>Which instance of the provider, e.g. the server's key; empty when there's only one.</summary>
    [MaxLength(256)]
    public string Scope { get; set; } = "";

    [MaxLength(256)]
    public string ExternalKey { get; set; } = "";

    /// <summary>The source's title for the game, as last seen.</summary>
    [MaxLength(512)]
    public string? Title { get; set; }

    public DateTime FirstSeenOn { get; set; }
    public DateTime LastSeenOn { get; set; }
}

public enum GameLayerKind
{
    /// <summary>The game's own files: an install folder.</summary>
    Base,

    /// <summary>Files applied over the base (mods, fixes, emulator files); Stage 3.</summary>
    Overlay,
}

/// <summary>A set of files that makes up the game on disk: the base install or an overlay.</summary>
[Table("GameLayers")]
public class GameLayer
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    public GameLayerKind Kind { get; set; }

    /// <summary>Unique within the record; "base" for the base layer.</summary>
    [MaxLength(128)]
    public string Name { get; set; } = "";

    /// <summary>Order applied, lowest first; 0 for the base.</summary>
    public int Order { get; set; }

    /// <summary>Where the layer's files are (the install folder for the base).</summary>
    [MaxLength(1024)]
    public string? RootPath { get; set; }

    [MaxLength(128)]
    public string? Version { get; set; }

    /// <summary><c>tree:blake3:{hex}</c> of the layer's files, as last computed; null when not hashed (or stale).</summary>
    [MaxLength(80)]
    public string? TreeHash { get; set; }

    public DateTime? HashedOn { get; set; }

    public DateTime CreatedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
}

public enum GamePathType
{
    File,
    Registry,
}

/// <summary>A save or config location; replaced per <see cref="Source"/> (see <see cref="PathSources"/>).</summary>
public abstract class GamePathEntry
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    [MaxLength(1024)]
    public string Path { get; set; } = "";

    public GamePathType Type { get; set; }

    [MaxLength(1024)]
    public string? WorkingDirectory { get; set; }

    public bool IsRegex { get; set; }

    /// <summary>The platforms it applies to, as named by its source (e.g. <c>Windows, Linux</c>); null for all.</summary>
    [MaxLength(128)]
    public string? Platforms { get; set; }

    [MaxLength(32)]
    public string Source { get; set; } = "";

    [MaxLength(512)]
    public string? Description { get; set; }
}

/// <summary>
/// Where a game keeps its saves. A merged view of its sources: cloud save sync is still driven by the install
/// manifest, never by this table.
/// </summary>
[Table("GameSavePaths")]
public class GameSavePath : GamePathEntry;

/// <summary>Where a game keeps its config. Display only, never synced.</summary>
[Table("GameConfigPaths")]
public class GameConfigPath : GamePathEntry;

/// <summary>
/// A play session: one the launcher ran itself, or one a server recorded (<see cref="ServerSessionId"/>, synced
/// from its library). Not loaded with the record; the record's <see cref="GameRecord.ProgressionState"/> is the
/// sum of its ended sessions.
/// </summary>
[Table("LocalPlaySessions")]
public class LocalPlaySession
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }

    public DateTime StartedOn { get; set; }

    /// <summary>Null while running, or when the launcher stopped before the game did (never counted).</summary>
    public DateTime? EndedOn { get; set; }

    /// <summary>The Lapis device id of the machine it ran on.</summary>
    [MaxLength(64)]
    public string? DeviceId { get; set; }

    /// <summary>The server user it was played as, when known.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The server's id for it, for a session synced from a server; null for one Lapis ran.</summary>
    public Guid? ServerSessionId { get; set; }
}
