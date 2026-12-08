namespace LANCommander.Custom.Contracts;

/// <summary>
/// The Lapis server API: its version, routes and features. A launcher reads
/// <see cref="Routes.Capabilities"/> first and only calls what the server lists, so it keeps working,
/// degraded, against an older Lapis server or a stock LANCommander server (which answers 404).
/// </summary>
public static class LapisApi
{
    /// <summary>
    /// The contract version this build speaks. Raised only for breaking changes; additions (new
    /// fields, new features) keep the version and are detected through <see cref="Features"/>.
    /// </summary>
    public const int Version = 1;

    /// <summary>Response header carrying <see cref="Version"/> on every Lapis endpoint.</summary>
    public const string VersionHeader = "X-Lapis-Api-Version";

    public static class Routes
    {
        public const string Base = "/api/Custom";

        /// <summary>GET: <see cref="LapisCapabilities"/>. Anonymous, for feature detection.</summary>
        public const string Capabilities = Base + "/Capabilities";

        /// <summary>GET: the default <see cref="Bridges.BridgeProfileDocument"/>; <c>?gameId=</c> gives a game's, merged over the default.</summary>
        public const string BridgeProfile = Base + "/BridgeProfile";

        /// <summary>GET: <see cref="Achievements.GameAchievementsResponse"/> for the calling user.</summary>
        public static string GameAchievements(Guid gameId) => $"{Base}/Games/{gameId}/Achievements";

        /// <summary>POST <see cref="Achievements.AchievementUnlockRequest"/>, returns <see cref="Achievements.AchievementUnlockResponse"/>.</summary>
        public static string UnlockAchievements(Guid gameId) => $"{Base}/Games/{gameId}/Achievements/Unlock";

        /// <summary>
        /// POST <see cref="Achievements.AchievementProgressRequest"/>, returns <see cref="Achievements.AchievementProgressResponse"/>.
        /// Listed as <see cref="Features.AchievementProgress"/>.
        /// </summary>
        public static string AchievementProgress(Guid gameId) => $"{Base}/Games/{gameId}/Achievements/Progress";

        /// <summary>GET: an achievement's icon; <c>?variant=gray</c> for the locked one.</summary>
        public static string AchievementIcon(Guid achievementId) => $"{Base}/Achievements/{achievementId}/Icon";

        /// <summary>
        /// POST (administrators): imports <c>steam_settings/achievements.json</c> and its icons from the game's
        /// latest archive, returns <see cref="Achievements.AchievementArchiveImportResponse"/>. Listed as
        /// <see cref="Features.AchievementArchiveImport"/>.
        /// </summary>
        public static string ImportAchievementsFromArchive(Guid gameId) => $"{Base}/Games/{gameId}/Achievements/ImportFromArchive";
    }

    /// <summary>Feature keys listed in <see cref="LapisCapabilities.Features"/>.</summary>
    public static class Features
    {
        public const string BridgeProfiles = "bridge-profiles";
        public const string Achievements = "achievements";

        /// <summary>The server can import a game's achievements from its archive in one call.</summary>
        public const string AchievementArchiveImport = "achievements.archive-import";

        /// <summary>
        /// The server takes incremental progress (<see cref="Routes.AchievementProgress"/>), merges it so it
        /// never goes back, unlocks achievements whose progress completes, and returns progress with the list.
        /// </summary>
        public const string AchievementProgress = "achievements.progress";
    }
}

/// <summary>What a Lapis server offers.</summary>
public sealed class LapisCapabilities
{
    public int ApiVersion { get; set; } = LapisApi.Version;

    /// <summary>The lowest contract version the server still answers.</summary>
    public int MinApiVersion { get; set; } = 1;

    public List<string> Features { get; set; } = [];
}
