namespace Lapis.Launcher.Core.Catalog;

public enum ArtworkKind
{
    /// <summary>2:3 cover.</summary>
    Poster,

    /// <summary>Wide background behind the game page's header.</summary>
    Hero,

    /// <summary>Transparent title logo.</summary>
    Logo,

    /// <summary>Landscape store capsule.</summary>
    Header,

    Icon,
    Screenshot,
    Video,
    Other,
}

/// <param name="LocalPath">The cached file on disk, when there is one: what pages show first.</param>
/// <param name="RemoteUrl">Where it came from, to fetch it again or when there's no local copy.</param>
public sealed record ArtworkImage(ArtworkKind Kind, string? LocalPath, string? RemoteUrl = null, int SortOrder = 0)
{
    public bool IsLocal => !string.IsNullOrEmpty(LocalPath) && File.Exists(LocalPath);

    /// <summary>The local file if it exists, else the remote URL.</summary>
    public string? Best => IsLocal ? LocalPath : RemoteUrl ?? (string.IsNullOrEmpty(LocalPath) ? null : LocalPath);
}

/// <summary>
/// A game's pictures: local files first (<c>{data}/Media/...</c>), remote URLs second. Installed and staged games
/// must render entirely from local files.
/// </summary>
public sealed record ArtworkSet
{
    public static readonly ArtworkSet Empty = new();

    public IReadOnlyList<ArtworkImage> Images { get; init; } = [];

    public ArtworkImage? Poster => First(ArtworkKind.Poster);
    public ArtworkImage? Hero => First(ArtworkKind.Hero);
    public ArtworkImage? Logo => First(ArtworkKind.Logo);
    public ArtworkImage? Header => First(ArtworkKind.Header);
    public ArtworkImage? Icon => First(ArtworkKind.Icon);

    public IReadOnlyList<ArtworkImage> Screenshots
        => Images.Where(i => i.Kind == ArtworkKind.Screenshot).OrderBy(i => i.SortOrder).ToList();

    public ArtworkImage? First(ArtworkKind kind)
        => Images.Where(i => i.Kind == kind).OrderByDescending(i => i.IsLocal).ThenBy(i => i.SortOrder).FirstOrDefault();

    /// <summary>The kinds a game page needs that have no local file.</summary>
    public IReadOnlyList<ArtworkKind> MissingLocally(params ArtworkKind[] kinds)
        => (kinds.Length == 0 ? [ArtworkKind.Poster, ArtworkKind.Hero, ArtworkKind.Logo] : kinds)
            .Where(k => !Images.Any(i => i.Kind == k && i.IsLocal))
            .ToList();
}
