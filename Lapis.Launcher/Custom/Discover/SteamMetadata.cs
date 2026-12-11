using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>
/// A Steam store page (<c>appdetails</c>) as a game's metadata, cached in records.db so a game from Steam opens
/// complete offline: descriptions, credits, genres, release date, Steam's feature categories, DRM and account
/// notices, and screenshot URLs.
/// </summary>
public static class SteamMetadata
{
    public const string Source = "steam";

    /// <summary>Kernel anti-cheats a store notice may name.</summary>
    private static readonly string[] AntiCheats = ["Easy Anti-Cheat", "EasyAntiCheat", "BattlEye", "Vanguard", "Ricochet", "nProtect", "GameGuard", "XIGNCODE", "FACEIT", "EQU8", "mhyprot"];

    public static GameMetadata From(DiscoverAppDetails details, DateTime fetchedOn)
    {
        var notices = string.Join(" ", new[] { details.DrmNotice, details.AccountNotice }.Where(n => !string.IsNullOrWhiteSpace(n)));

        var antiCheat = AntiCheats
            .Where(a => notices.Contains(a, StringComparison.OrdinalIgnoreCase))
            .Select(a => a == "EasyAntiCheat" ? "Easy Anti-Cheat" : a)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var compatibility = details.Compatibility;

        return new GameMetadata
        {
            Description = Blank(details.Description),
            ShortDescription = Blank(details.ShortDescription),
            Developers = details.Developers.ToList(),
            Publishers = details.Publishers.ToList(),
            Genres = details.Genres.ToList(),
            Categories = details.CategoryIds.Select(c => c.ToString(CultureInfo.InvariantCulture)).ToList(),
            ReleasedOn = ParseDate(details.ReleaseDate),
            Singleplayer = details.CategoryIds.Contains(2),
            StoreUrl = $"https://store.steampowered.com/app/{details.AppId}/",
            Protection = new ProtectionInfo(
                string.IsNullOrWhiteSpace(details.DrmNotice) ? [] : [details.DrmNotice.Trim()],
                antiCheat,
                string.IsNullOrWhiteSpace(notices) ? null : notices,
                !string.IsNullOrWhiteSpace(details.AccountNotice)),
            Source = Source,
            FetchedOn = fetchedOn,
        };
    }

    /// <summary>The page's screenshots, by URL (cached by whoever shows them).</summary>
    public static IReadOnlyList<ArtworkImage> Screenshots(DiscoverAppDetails details)
        => details.Screenshots.Select((url, i) => new ArtworkImage(ArtworkKind.Screenshot, null, url, i)).ToList();

    /// <summary>Steam's release dates (<c>18 Nov, 2004</c>, <c>Nov 18, 2004</c>); null for "Coming soon" and the like.</summary>
    public static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string[] formats = ["d MMM, yyyy", "MMM d, yyyy", "d MMMM, yyyy", "MMMM d, yyyy", "MMM yyyy", "yyyy"];

        return DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out date)
            ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
            : null;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
