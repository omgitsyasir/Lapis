namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// A user's progress toward an achievement (Lapis-owned table <c>Lapis_UserAchievementProgress</c>), kept
/// apart from <see cref="UserAchievement"/> so a row there still always means "unlocked". Progress only
/// ever goes up (<see cref="LANCommander.Custom.Contracts.Achievements.AchievementProgressMath"/>).
/// </summary>
public class UserAchievementProgress
{
    public Guid Id { get; set; }

    /// <summary>The upstream user (foreign key to <c>Users</c>, cascade on delete).</summary>
    public Guid UserId { get; set; }

    public Guid GameAchievementId { get; set; }

    public GameAchievement? GameAchievement { get; set; }

    public int CurrentProgress { get; set; }

    /// <summary>The maximum the game reported, or the schema's; 0 when unknown.</summary>
    public int MaxProgress { get; set; }

    /// <summary>When the furthest progress was reported, UTC.</summary>
    public DateTime UpdatedAt { get; set; }
}
