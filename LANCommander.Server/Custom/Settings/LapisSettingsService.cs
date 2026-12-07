using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Settings;

/// <summary>Lapis server settings, stored in <c>Lapis_Settings</c>.</summary>
public sealed class LapisSettingsService(LapisDatabase database)
{
    public const string SteamWebApiKey = "Steam.WebApiKey";

    /// <summary>Base URLs tried in order for Steam achievement icons, one per line (<see cref="GetSteamIconCdnBaseUrlsAsync"/>).</summary>
    public const string SteamIconCdnBaseUrls = "Steam.IconCdnBaseUrls";

    /// <summary>Newer apps are only on the Fastly host; the legacy Akamai host is what the schema API still returns.</summary>
    public static readonly IReadOnlyList<string> DefaultSteamIconCdnBaseUrls =
    [
        "https://shared.fastly.steamstatic.com/community_assets/images/apps",
        "https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps",
    ];

    /// <summary>The configured icon CDN base URLs (https only, no trailing slash), or the defaults when none are set.</summary>
    public async Task<IReadOnlyList<string>> GetSteamIconCdnBaseUrlsAsync(CancellationToken cancellationToken = default)
    {
        var urls = ParseUrlList(await GetAsync(SteamIconCdnBaseUrls, cancellationToken));

        return urls.Count > 0 ? urls : DefaultSteamIconCdnBaseUrls;
    }

    /// <summary>One absolute https URL per line; blank lines, <c>#</c> comments, duplicates and anything else are dropped.</summary>
    public static IReadOnlyList<string> ParseUrlList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        return text.Split('\n')
            .Select(line => line.Trim().TrimEnd('/'))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Where(line => Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        return await context.Settings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SetAsync(string key, string? value, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var setting = await context.Settings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);

        if (setting == null)
        {
            setting = new LapisSetting { Key = key };
            context.Settings.Add(setting);
        }

        setting.Value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        setting.UpdatedOn = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
    }
}
