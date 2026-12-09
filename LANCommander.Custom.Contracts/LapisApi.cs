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

        /// <summary>GET: <see cref="Devices.ClientDevicesResponse"/>, the calling user's devices. Listed as <see cref="Features.Devices"/>.</summary>
        public const string Devices = Base + "/Devices";

        /// <summary>POST <see cref="Devices.ClientDeviceRegisterRequest"/>, returns <see cref="Devices.ClientDeviceInfo"/>.</summary>
        public const string RegisterDevice = Base + "/Devices/Register";

        /// <summary>PUT <see cref="Devices.ClientDeviceRenameRequest"/> renames; DELETE forgets the device (its saves keep their files).</summary>
        public static string Device(Guid deviceId) => $"{Base}/Devices/{deviceId}";

        /// <summary>POST <see cref="Devices.ClientDeviceLinkRequest"/>: this launcher becomes the existing device.</summary>
        public static string LinkDevice(Guid deviceId) => $"{Base}/Devices/{deviceId}/Link";

        /// <summary>GET: <see cref="Saves.GameSavesResponse"/>. Listed as <see cref="Features.SaveBranches"/>.</summary>
        public static string GameSaves(Guid gameId) => $"{Base}/Games/{gameId}/Saves";

        /// <summary>GET: one save's <see cref="Saves.CloudSaveInfo"/> with every save path's files.</summary>
        public static string SaveContents(Guid saveId) => $"{Base}/Saves/{saveId}/Contents";

        /// <summary>GET: <see cref="Saves.GamePlaySessionsResponse"/> for the calling user.</summary>
        public static string GamePlaySessions(Guid gameId) => $"{Base}/Games/{gameId}/PlaySessions";

        /// <summary>
        /// GET: <see cref="ConfigPaths.GameConfigPathsResponse"/>; PUT (administrators)
        /// <see cref="ConfigPaths.GameConfigPathsRequest"/>. Listed as <see cref="Features.ConfigPaths"/>.
        /// </summary>
        public static string GameConfigPaths(Guid gameId) => $"{Base}/Games/{gameId}/ConfigPaths";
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

        /// <summary>
        /// The server records the device (<see cref="Devices.LapisDeviceHeaders"/>) behind uploads and play
        /// sessions, and lists, renames and links the user's devices.
        /// </summary>
        public const string Devices = "devices";

        /// <summary>
        /// Saves carry a parent and a branch status (<see cref="Saves.LapisSaveHeaders"/>), their contents
        /// can be listed, and uploads and latest downloads answer with <see cref="Saves.LapisSaveHeaders.SaveId"/>.
        /// </summary>
        public const string SaveBranches = "saves.branches";

        /// <summary>Per-game config paths (<see cref="Routes.GameConfigPaths"/>).</summary>
        public const string ConfigPaths = "config-paths";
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
