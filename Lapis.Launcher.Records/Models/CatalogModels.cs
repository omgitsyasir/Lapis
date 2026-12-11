using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Lapis.Launcher.Records.Models;

/// <summary>
/// What a game page shows about a game, kept so it opens complete offline: from its server, a store
/// (<c>appdetails</c>), LapisPacker or the player. Taxonomy and protection are JSON columns.
/// </summary>
[Table("GameMetadata")]
public class GameMetadataEntry
{
    [Key]
    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    public string? Description { get; set; }

    [MaxLength(2048)]
    public string? ShortDescription { get; set; }

    public string? Notes { get; set; }

    [MaxLength(256)]
    public string? Engine { get; set; }

    public DateTime? ReleasedOn { get; set; }

    [MaxLength(1024)]
    public string? StoreUrl { get; set; }

    [MaxLength(1024)]
    public string? Website { get; set; }

    /// <summary>JSON column.</summary>
    public GameTaxonomy Taxonomy { get; set; } = new();

    /// <summary>JSON column: known DRM and anti-cheat; null when nothing is known.</summary>
    public ProtectionProfile? Protection { get; set; }

    /// <summary>Who it last came from (<c>lapis-server</c>, <c>steam</c>, <c>lapispacker</c>, <c>manual</c>).</summary>
    [MaxLength(64)]
    public string? Source { get; set; }

    public DateTime? FetchedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
}

public sealed record GameTaxonomy
{
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyList<string> Developers { get; init; } = [];
    public IReadOnlyList<string> Publishers { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];

    public bool Equals(GameTaxonomy? other)
        => other is not null && SchemaVersion == other.SchemaVersion
           && Developers.SequenceEqual(other.Developers) && Publishers.SequenceEqual(other.Publishers)
           && Genres.SequenceEqual(other.Genres) && Tags.SequenceEqual(other.Tags) && Platforms.SequenceEqual(other.Platforms)
           && Collections.SequenceEqual(other.Collections) && Categories.SequenceEqual(other.Categories);

    public override int GetHashCode() => HashCode.Combine(Developers.Count, Genres.Count, Tags.Count, Platforms.Count);
}

public sealed record ProtectionProfile
{
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyList<string> Drm { get; init; } = [];
    public IReadOnlyList<string> AntiCheat { get; init; } = [];
    public string? Notice { get; init; }
    public bool RequiresThirdPartyAccount { get; init; }

    public bool Equals(ProtectionProfile? other)
        => other is not null && SchemaVersion == other.SchemaVersion && Drm.SequenceEqual(other.Drm)
           && AntiCheat.SequenceEqual(other.AntiCheat) && Notice == other.Notice && RequiresThirdPartyAccount == other.RequiresThirdPartyAccount;

    public override int GetHashCode() => HashCode.Combine(Drm.Count, AntiCheat.Count, Notice);
}

/// <summary>
/// One picture of a game: a server's media item, a store's image, or one the player chose. Its file is cached in
/// the media folder (<see cref="LocalPath"/>); <see cref="RemoteUrl"/> is where it came from.
/// </summary>
[Table("GameArtwork")]
public class GameArtwork
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    /// <summary><c>Poster</c>, <c>Hero</c>, <c>Logo</c>, <c>Header</c>, <c>Icon</c>, <c>Screenshot</c>, <c>Video</c>, <c>Other</c>.</summary>
    [MaxLength(16)]
    public string Kind { get; set; } = "Other";

    /// <summary>The SDK's media type name, for a server's media (<c>Cover</c>, <c>Background</c>, <c>Manual</c>...).</summary>
    [MaxLength(32)]
    public string? MediaType { get; set; }

    /// <summary>The server's media id, for a server's media; unique per record.</summary>
    public Guid? ServerMediaId { get; set; }

    /// <summary>The server's file id; cached files are named <c>{FileId}-{Crc32}</c>.</summary>
    public Guid? FileId { get; set; }

    [MaxLength(8)]
    public string? Crc32 { get; set; }

    [MaxLength(255)]
    public string? MimeType { get; set; }

    [MaxLength(64)]
    public string? Name { get; set; }

    [MaxLength(1024)]
    public string? LocalPath { get; set; }

    [MaxLength(2048)]
    public string? RemoteUrl { get; set; }

    /// <summary>Who it came from (<c>lapis-server</c>, <c>steam</c>, <c>manual</c>).</summary>
    [MaxLength(64)]
    public string? Source { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
}

/// <summary>
/// A game's install on this computer and the player's choices for it, whatever installed it. The install folder
/// is also the record's base layer when the game has its own folder; an addon that installs into its base game's
/// folder keeps the folder here only.
/// </summary>
[Table("GameInstallations")]
public class GameInstallation
{
    [Key]
    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    /// <summary>A <c>GameState</c> name (<c>Available</c>, <c>Installed</c>, <c>Staged</c>, <c>Broken</c>...).</summary>
    [MaxLength(16)]
    public string State { get; set; } = "Available";

    [MaxLength(1024)]
    public string? InstallDirectory { get; set; }

    [MaxLength(128)]
    public string? InstalledVersion { get; set; }

    /// <summary>The server's id for the installed version, when installed against a known version.</summary>
    public Guid? InstalledVersionId { get; set; }

    public DateTime? InstalledOn { get; set; }

    /// <summary>Queue updates as soon as they're found; turned off to keep the installed version.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>The player's game option values (JSON), written into the manifest before each launch.</summary>
    public string? Options { get; set; }

    /// <summary>The player's redistributable option values (JSON: redistributable id → option key → value).</summary>
    public string? RedistributableOptions { get; set; }

    [MaxLength(1024)]
    public string? ExecutablePath { get; set; }

    /// <summary>Why it's <c>Broken</c> or <c>Staged</c>.</summary>
    [MaxLength(1024)]
    public string? StateDetail { get; set; }

    public DateTime UpdatedOn { get; set; }
}

/// <summary>
/// What a server says about one of its games, as of its last library sync: type and install behaviour, the
/// version it offers, option schema, tools and redistributables, and whether the player's library holds it.
/// Unique per (server, game).
/// </summary>
[Table("ServerCatalogEntries")]
public class ServerCatalogEntry
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }
    public virtual GameRecord? GameRecord { get; set; }

    [MaxLength(256)]
    public string ServerKey { get; set; } = "";

    public Guid ServerGameId { get; set; }

    /// <summary>The SDK's <c>GameType</c> name.</summary>
    [MaxLength(32)]
    public string GameType { get; set; } = "MainGame";

    /// <summary>The SDK's <c>GameInstallLocation</c> name.</summary>
    [MaxLength(32)]
    public string InstallTo { get; set; } = "OwnDirectory";

    public bool ShowInLibrary { get; set; } = true;

    /// <summary>The server's id of the game this one extends (addons, mods, expansions).</summary>
    public Guid? BaseGameId { get; set; }

    [MaxLength(128)]
    public string? LatestVersion { get; set; }

    public Guid? LatestVersionId { get; set; }

    public string? OptionSchema { get; set; }

    /// <summary>The signed-in player's library on that server holds it.</summary>
    public bool InLibrary { get; set; }

    /// <summary>JSON column: the server's external ids (<c>Steam</c>, <c>GOG</c>...).</summary>
    public IReadOnlyList<ExternalIdEntry> ExternalIds { get; set; } = [];

    /// <summary>JSON column.</summary>
    public IReadOnlyList<NamedRef> Redistributables { get; set; } = [];

    public DateTime? ServerCreatedOn { get; set; }
    public DateTime? ServerUpdatedOn { get; set; }

    /// <summary>When this launcher last took the server's copy; a newer server <c>UpdatedOn</c> means re-import.</summary>
    public DateTime ImportedOn { get; set; }
}

public sealed record ExternalIdEntry(string Provider, string ExternalId);

public sealed record NamedRef(Guid Id, string Name);

/// <summary>A server's tool (an app installed into games' folders), as of the last sync.</summary>
[Table("ServerTools")]
public class ServerTool
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(256)]
    public string ServerKey { get; set; } = "";

    public Guid ToolId { get; set; }

    [MaxLength(512)]
    public string Name { get; set; } = "";

    public string? Description { get; set; }
    public string? Notes { get; set; }

    [MaxLength(128)]
    public string? LatestVersion { get; set; }

    /// <summary>JSON column: the server games it's for.</summary>
    public IReadOnlyList<Guid> GameIds { get; set; } = [];

    public DateTime? ServerCreatedOn { get; set; }
    public DateTime? ServerUpdatedOn { get; set; }
    public DateTime ImportedOn { get; set; }
}

/// <summary>A tool's install into one game's folder. A tool shared by games has one row per game.</summary>
[Table("GameToolInstalls")]
public class GameToolInstall
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(256)]
    public string ServerKey { get; set; } = "";

    public Guid ServerGameId { get; set; }
    public Guid ToolId { get; set; }

    public bool Installed { get; set; }

    [MaxLength(1024)]
    public string? InstallDirectory { get; set; }

    [MaxLength(128)]
    public string? InstalledVersion { get; set; }

    public DateTime? InstalledOn { get; set; }
}
