using System.Collections.Generic;
using System.Linq;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>
/// What Lapis's runtime can do for a Steam game, read from its store page: <c>appdetails</c> categories for the
/// features, and <c>drm_notice</c> / <c>ext_user_account_notice</c> for what may get in the way. A guide on the store
/// page, not a promise: the overlay works through the game's Steamworks calls, which these categories say it makes.
/// </summary>
public sealed record OverlayCompatibility(
    bool Achievements,
    bool Multiplayer,
    bool Controller,
    bool CloudSaves,
    IReadOnlyList<string> Notices)
{
    public const int MultiPlayer = 1;
    public const int PartialController = 18;
    public const int SteamAchievements = 22;
    public const int SteamCloud = 23;
    public const int FullController = 28;
    public const int OnlineCoop = 38;
    public const int SharedSplitScreen = 39;
    public const int LanCoop = 48;

    /// <summary>Standard Steamworks with nothing in the way: no third-party DRM, no outside account or anti-cheat.</summary>
    public bool IsReady => Notices.Count == 0;

    public static OverlayCompatibility From(IEnumerable<int> categoryIds, string? drmNotice, string? accountNotice)
    {
        var ids = categoryIds.ToHashSet();
        var notices = new List<string>();

        if (!string.IsNullOrWhiteSpace(drmNotice))
            notices.Add($"Third-party DRM: {drmNotice.Trim()}");

        if (!string.IsNullOrWhiteSpace(accountNotice))
            notices.Add($"Needs an outside account: {accountNotice.Trim()}");

        return new OverlayCompatibility(
            ids.Contains(SteamAchievements),
            ids.Overlaps([MultiPlayer, OnlineCoop, LanCoop, SharedSplitScreen]),
            ids.Overlaps([FullController, PartialController]),
            ids.Contains(SteamCloud),
            notices);
    }
}
