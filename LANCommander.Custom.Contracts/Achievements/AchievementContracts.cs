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

    /// <summary>
    /// The user's progress toward it (e.g. 18 of 25 kills); 0 when none was reported. Equals
    /// <see cref="MaxProgress"/> once unlocked. Absent (0) from servers without
    /// <see cref="LapisApi.Features.AchievementProgress"/>.
    /// </summary>
    public int CurrentProgress { get; set; }

    /// <summary>What <see cref="CurrentProgress"/> counts up to; 0 when the achievement has no progress.</summary>
    public int MaxProgress { get; set; }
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

/// <summary>
/// Progress toward achievements the launcher saw a game report, to record for the calling user
/// (<see cref="LapisApi.Routes.AchievementProgress"/>). Listed as <see cref="LapisApi.Features.AchievementProgress"/>.
/// </summary>
public sealed class AchievementProgressRequest
{
    public List<AchievementProgressUpdate> Progress { get; set; } = [];
}

public sealed class AchievementProgressUpdate
{
    public string ApiName { get; set; } = "";

    public int CurrentProgress { get; set; }

    /// <summary>What the game says it counts up to; 0 when unknown. The schema's own maximum wins when it has one.</summary>
    public int MaxProgress { get; set; }

    /// <summary>When the game reported it, UTC; the server's time when omitted. Becomes the unlock time if this completes it.</summary>
    public DateTime? UpdatedAt { get; set; }
}

public sealed class AchievementProgressResponse
{
    /// <summary>The stored progress of every known achievement in the request, after merging.</summary>
    public List<AchievementProgressState> Progress { get; set; } = [];

    /// <summary>Achievements this request completed, now unlocked.</summary>
    public List<string> Unlocked { get; set; } = [];

    /// <summary>Names the game's schema doesn't have; ignored.</summary>
    public List<string> Unknown { get; set; } = [];
}

public sealed class AchievementProgressState
{
    public string ApiName { get; set; } = "";

    public int CurrentProgress { get; set; }

    public int MaxProgress { get; set; }

    public bool Unlocked { get; set; }
}

/// <summary>
/// How progress reports combine, the same on the server and in the launcher: progress never goes back,
/// so reports from several PCs, arriving in any order, end at the furthest any of them got.
/// </summary>
public static class AchievementProgressMath
{
    /// <summary>
    /// The maximum to use: the schema's when it has one, else the larger reported one (a game may say
    /// nothing about it in one report and name it in the next).
    /// </summary>
    public static int MergeMax(int schemaMax, int existingMax, int incomingMax)
        => schemaMax > 0 ? schemaMax : Math.Max(Math.Max(existingMax, incomingMax), 0);

    /// <summary>
    /// The furthest of <paramref name="existingCurrent"/> and <paramref name="incomingCurrent"/>, never
    /// negative and never past <paramref name="max"/> when there is one.
    /// </summary>
    public static int MergeCurrent(int existingCurrent, int incomingCurrent, int max)
    {
        var current = Math.Max(Math.Max(existingCurrent, incomingCurrent), 0);

        return max > 0 ? Math.Min(current, max) : current;
    }

    /// <summary>Progress that has reached its maximum: the achievement unlocks.</summary>
    public static bool IsComplete(int current, int max) => max > 0 && current >= max;
}
