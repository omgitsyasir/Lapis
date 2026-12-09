namespace LANCommander.Custom.Contracts.ConfigPaths;

/// <summary>
/// Where a game keeps its configuration (graphics, input, ...), shaped like upstream's save paths.
/// Display and metadata only: configs differ per device, so they are never part of cloud saves.
/// </summary>
public sealed class GameConfigPathInfo
{
    public Guid Id { get; set; }

    /// <summary><c>File</c> or <c>Registry</c>.</summary>
    public string Type { get; set; } = "File";

    /// <summary>With <c>{InstallDir}</c> or <c>%VARIABLES%</c>, as save paths use them; a registry key for <c>Registry</c>.</summary>
    public string Path { get; set; } = "";

    public string? WorkingDirectory { get; set; }

    public bool IsRegex { get; set; }

    /// <summary>Upstream's <c>RuntimePlatform</c> flags by name, e.g. <c>Windows, Linux</c>; empty for any.</summary>
    public string? Platforms { get; set; }

    public string? Description { get; set; }

    /// <summary>Who added it: <c>Manual</c>, <c>LapisPacker</c>, ...</summary>
    public string? Source { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>A game's config paths.</summary>
public sealed class GameConfigPathsResponse
{
    public Guid GameId { get; set; }

    public List<GameConfigPathInfo> ConfigPaths { get; set; } = [];
}

/// <summary>
/// PUT body (administrators): the game's config paths from one source. With
/// <see cref="ReplaceSource"/> set, the source's existing paths not listed are removed; paths
/// from other sources are never touched. Paths are matched by type and path, ignoring case.
/// </summary>
public sealed class GameConfigPathsRequest
{
    public List<GameConfigPathInfo> ConfigPaths { get; set; } = [];

    /// <summary>The source the paths are stored under, e.g. <c>LapisPacker</c>; default <c>Manual</c>.</summary>
    public string? Source { get; set; }

    public bool ReplaceSource { get; set; } = true;
}
