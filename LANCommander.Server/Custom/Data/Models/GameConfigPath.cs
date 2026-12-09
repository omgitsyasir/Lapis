using LANCommander.SDK.Enums;

namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// Where a game keeps its configuration (Lapis-owned table <c>Lapis_GameConfigPaths</c>), shaped like
/// upstream's save paths. Display and metadata only; never packed into cloud saves.
/// </summary>
public class GameConfigPath
{
    public Guid Id { get; set; }

    /// <summary>The upstream game (foreign key to <c>Games</c>, cascade on delete).</summary>
    public Guid GameId { get; set; }

    public SavePathType Type { get; set; } = SavePathType.File;

    public string Path { get; set; } = "";

    public string? WorkingDirectory { get; set; }

    public bool IsRegex { get; set; }

    public RuntimePlatform Platforms { get; set; }

    public string? Description { get; set; }

    /// <summary>Who added it: <c>Manual</c>, <c>LapisPacker</c>, ...</summary>
    public string Source { get; set; } = GameConfigPathSources.Manual;

    public int SortOrder { get; set; }

    public DateTime CreatedOn { get; set; }

    public DateTime UpdatedOn { get; set; }
}

public static class GameConfigPathSources
{
    public const string Manual = "Manual";
    public const string LapisPacker = "LapisPacker";
}
