namespace LANCommander.Server.Custom.Data.Models;

/// <summary>A user's unlock of an achievement (Lapis-owned table <c>Lapis_UserAchievements</c>).</summary>
public class UserAchievement
{
    public Guid Id { get; set; }

    /// <summary>The upstream user (foreign key to <c>Users</c>, cascade on delete).</summary>
    public Guid UserId { get; set; }

    public Guid GameAchievementId { get; set; }

    public GameAchievement? GameAchievement { get; set; }

    /// <summary>When it was unlocked, UTC.</summary>
    public DateTime UnlockedAt { get; set; }
}
