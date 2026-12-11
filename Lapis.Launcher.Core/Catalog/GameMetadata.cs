namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// What a game page shows about a game, kept locally (records.db) so it opens fully offline: description,
/// credits, release date, taxonomy and what the store says about DRM and anti-cheat.
/// </summary>
public sealed record GameMetadata
{
    public static readonly GameMetadata Empty = new();

    /// <summary>Plain text (a store's HTML is converted before it's stored).</summary>
    public string? Description { get; init; }

    public string? ShortDescription { get; init; }
    public string? Notes { get; init; }

    public IReadOnlyList<string> Developers { get; init; } = [];
    public IReadOnlyList<string> Publishers { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];

    public string? Engine { get; init; }
    public DateTime? ReleasedOn { get; init; }
    public bool Singleplayer { get; init; }
    public IReadOnlyList<MultiplayerMode> MultiplayerModes { get; init; } = [];

    public string? StoreUrl { get; init; }
    public string? Website { get; init; }

    public ProtectionInfo Protection { get; init; } = ProtectionInfo.None;

    /// <summary>Who it came from (<c>steam</c>, <c>lapis-server</c>, <c>lapispacker</c>, <c>manual</c>).</summary>
    public string? Source { get; init; }

    public DateTime? FetchedOn { get; init; }

    /// <summary>Nothing worth showing on an Overview tab.</summary>
    public bool IsEmpty
        => string.IsNullOrWhiteSpace(Description) && string.IsNullOrWhiteSpace(ShortDescription)
           && Developers.Count == 0 && Publishers.Count == 0 && Genres.Count == 0 && ReleasedOn == null;

    public bool Equals(GameMetadata? other)
        => other is not null
           && Description == other.Description && ShortDescription == other.ShortDescription && Notes == other.Notes
           && Developers.SequenceEqual(other.Developers) && Publishers.SequenceEqual(other.Publishers)
           && Genres.SequenceEqual(other.Genres) && Tags.SequenceEqual(other.Tags)
           && Platforms.SequenceEqual(other.Platforms) && Collections.SequenceEqual(other.Collections)
           && Categories.SequenceEqual(other.Categories)
           && Engine == other.Engine && ReleasedOn == other.ReleasedOn && Singleplayer == other.Singleplayer
           && MultiplayerModes.SequenceEqual(other.MultiplayerModes)
           && StoreUrl == other.StoreUrl && Website == other.Website
           && Protection.Equals(other.Protection) && Source == other.Source && FetchedOn == other.FetchedOn;

    public override int GetHashCode() => HashCode.Combine(Description, Developers.Count, Genres.Count, ReleasedOn, Source);

    /// <summary>
    /// This metadata with <paramref name="other"/>'s values wherever this has none: a store's details fill a
    /// server's gaps without overwriting what the server says.
    /// </summary>
    public GameMetadata FillFrom(GameMetadata other) => this with
    {
        Description = Pick(Description, other.Description),
        ShortDescription = Pick(ShortDescription, other.ShortDescription),
        Notes = Pick(Notes, other.Notes),
        Developers = Developers.Count > 0 ? Developers : other.Developers,
        Publishers = Publishers.Count > 0 ? Publishers : other.Publishers,
        Genres = Genres.Count > 0 ? Genres : other.Genres,
        Tags = Tags.Count > 0 ? Tags : other.Tags,
        Platforms = Platforms.Count > 0 ? Platforms : other.Platforms,
        Collections = Collections.Count > 0 ? Collections : other.Collections,
        Categories = Categories.Count > 0 ? Categories : other.Categories,
        Engine = Pick(Engine, other.Engine),
        ReleasedOn = ReleasedOn ?? other.ReleasedOn,
        MultiplayerModes = MultiplayerModes.Count > 0 ? MultiplayerModes : other.MultiplayerModes,
        StoreUrl = Pick(StoreUrl, other.StoreUrl),
        Website = Pick(Website, other.Website),
        Protection = Protection.IsKnown ? Protection : other.Protection,
        Source = Source ?? other.Source,
        FetchedOn = FetchedOn ?? other.FetchedOn,
    };

    private static string? Pick(string? mine, string? theirs) => string.IsNullOrWhiteSpace(mine) ? theirs : mine;
}

/// <param name="Type">e.g. <c>Local</c>, <c>LAN</c>, <c>Online</c>.</param>
/// <param name="Protocol">e.g. <c>TCPIP</c>, <c>IPX</c>.</param>
public sealed record MultiplayerMode(string Type, string? Protocol, int MinPlayers, int MaxPlayers, int Spectators = 0, string? Description = null);

/// <summary>
/// DRM and anti-cheat a game is known to use. A game with any is <b>Check first</b>: no emulator or overlay is
/// ever applied to it automatically.
/// </summary>
/// <param name="Drm">Named DRM (<c>Denuvo</c>, <c>SteamStub</c>...).</param>
/// <param name="AntiCheat">Named anti-cheat (<c>EasyAntiCheat</c>, <c>BattlEye</c>...).</param>
/// <param name="Notice">The store's own words (Steam's <c>drm_notice</c> / account notice).</param>
/// <param name="RequiresThirdPartyAccount">The store says it needs another account (Ubisoft, EA...).</param>
public sealed record ProtectionInfo(
    IReadOnlyList<string> Drm,
    IReadOnlyList<string> AntiCheat,
    string? Notice = null,
    bool RequiresThirdPartyAccount = false)
{
    public static readonly ProtectionInfo None = new([], []);

    // Normalized: lowercase, no spaces or hyphens. Short markers only match a whole name.
    private static readonly string[] InvasiveDrm = ["denuvo", "vmprotect", "arxan"];
    private static readonly string[] KernelAntiCheat = ["easyanticheat", "battleye", "vanguard", "ricochet", "nprotect", "gameguard", "xigncode", "faceit", "equ8", "mhyprot"];
    private static readonly string[] ShortAntiCheat = ["eac"];

    /// <summary>Whether anything at all is known (an empty, unknown set is not "no DRM").</summary>
    public bool IsKnown => Drm.Count > 0 || AntiCheat.Count > 0 || !string.IsNullOrWhiteSpace(Notice) || RequiresThirdPartyAccount;

    /// <summary>Denuvo-class DRM or kernel anti-cheat: an emulator must never be injected automatically.</summary>
    public bool BlocksAutomaticOverlay
        => Drm.Any(d => ContainsAny(d, InvasiveDrm))
           || AntiCheat.Any(a => ContainsAny(a, KernelAntiCheat) || ShortAntiCheat.Contains(Normalize(a)))
           || (Notice is { } notice && (ContainsAny(notice, InvasiveDrm) || ContainsAny(notice, KernelAntiCheat)));

    /// <summary>Show <b>Check first</b> rather than <b>Ready</b>.</summary>
    public bool RequiresCaution => IsKnown;

    public bool Equals(ProtectionInfo? other)
        => other is not null && Drm.SequenceEqual(other.Drm) && AntiCheat.SequenceEqual(other.AntiCheat)
           && Notice == other.Notice && RequiresThirdPartyAccount == other.RequiresThirdPartyAccount;

    public override int GetHashCode() => HashCode.Combine(Drm.Count, AntiCheat.Count, Notice, RequiresThirdPartyAccount);

    private static bool ContainsAny(string value, string[] markers)
    {
        var normalized = Normalize(value);
        return markers.Any(normalized.Contains);
    }

    private static string Normalize(string value) => value.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
}
