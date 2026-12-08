namespace LANCommander.Server.Custom.Data.Models;

/// <summary>One achievement in a game's schema (Lapis-owned table <c>Lapis_GameAchievements</c>).</summary>
public class GameAchievement
{
    public Guid Id { get; set; }

    /// <summary>The upstream game (foreign key to <c>Games</c>, cascade on delete).</summary>
    public Guid GameId { get; set; }

    /// <summary>The game's own identifier, e.g. Steam's <c>name</c>. Unique per game.</summary>
    public string ApiName { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string? Description { get; set; }

    public bool Hidden { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The unlocked icon, a file in <see cref="IconStorageLocationId"/>.</summary>
    public Guid? IconFileId { get; set; }

    /// <summary>The locked (gray) icon, a file in <see cref="IconStorageLocationId"/>.</summary>
    public Guid? IconGrayFileId { get; set; }

    /// <summary>The media storage location holding the icon files.</summary>
    public Guid? IconStorageLocationId { get; set; }

    public string? IconMimeType { get; set; }

    public string? IconSourceUrl { get; set; }

    public string? IconGraySourceUrl { get; set; }

    /// <summary>
    /// What the achievement's progress counts up to (e.g. 25 kills), from the imported schema; 0 when it
    /// has no progress, or when the game reports the maximum itself.
    /// </summary>
    public int MaxProgress { get; set; }

    /// <summary>Where the schema came from: <c>Steam</c> or <c>Goldberg</c>.</summary>
    public string? Source { get; set; }

    public DateTime CreatedOn { get; set; }

    public DateTime UpdatedOn { get; set; }

    public List<UserAchievement> Unlocks { get; set; } = [];

    public List<UserAchievementProgress> Progress { get; set; } = [];
}
