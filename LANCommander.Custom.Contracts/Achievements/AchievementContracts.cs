namespace LANCommander.Custom.Contracts.Achievements;

/// <summary>A game's achievement schema, with the calling user's unlocks.</summary>
public sealed class GameAchievementsResponse
{
    public Guid GameId { get; set; }

    public List<AchievementInfo> Achievements { get; set; } = [];
}

/// <summary>One achievement, as the calling user sees it.</summary>
public sealed class AchievementInfo
{
    public Guid Id { get; set; }

    /// <summary>The game's own identifier for it (Steam's <c>name</c>); what unlocks refer to.</summary>
    public string ApiName { get; set; } = "";

    public string DisplayName { get; set; } = "";

    /// <summary>Null for a hidden achievement the user hasn't unlocked.</summary>
    public string? Description { get; set; }

    public bool Hidden { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Server-relative URL of the unlocked icon, or null.</summary>
    public string? IconUrl { get; set; }

    /// <summary>Server-relative URL of the locked (gray) icon, or null.</summary>
    public string? IconGrayUrl { get; set; }

    public bool Unlocked { get; set; }

    /// <summary>When the user unlocked it, UTC.</summary>
    public DateTime? UnlockedAt { get; set; }
}

/// <summary>Achievements the launcher saw unlock, to record for the calling user.</summary>
public sealed class AchievementUnlockRequest
{
    public List<AchievementUnlock> Unlocks { get; set; } = [];
}

public sealed class AchievementUnlock
{
    public string ApiName { get; set; } = "";

    /// <summary>When it unlocked, UTC; the server's time when omitted. Future times are clamped to now.</summary>
    public DateTime? UnlockedAt { get; set; }
}

public sealed class AchievementUnlockResponse
{
    /// <summary>Newly recorded unlocks.</summary>
    public List<string> Unlocked { get; set; } = [];

    /// <summary>Already unlocked before this request; unchanged.</summary>
    public List<string> AlreadyUnlocked { get; set; } = [];

    /// <summary>Names the game's schema doesn't have; ignored.</summary>
    public List<string> Unknown { get; set; } = [];
}

/// <summary>What importing a game's achievements from its archive changed.</summary>
public sealed class AchievementArchiveImportResponse
{
    /// <summary>Achievements the import added.</summary>
    public int Imported { get; set; }

    /// <summary>Achievements already stored that the import updated.</summary>
    public int Updated { get; set; }

    /// <summary>Achievements the game has now.</summary>
    public int Total { get; set; }

    public int IconsSaved { get; set; }

    /// <summary>Achievements already stored that the archive's file lacks; kept.</summary>
    public List<string> NotInSource { get; set; } = [];

    public List<string> Warnings { get; set; } = [];
}
