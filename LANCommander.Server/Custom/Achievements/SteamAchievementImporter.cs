using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;
using LANCommander.Server.Custom.Settings;
using LANCommander.Server.Data;
using LANCommander.Server.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>
/// Imports a game's achievement schema from the Steam Web API
/// (<c>ISteamUserStats/GetSchemaForGame/v2</c>), using the game's <c>Steam</c> external id and the
/// key saved under Settings, Integrations, Steam. Icons are downloaded and stored on the server.
/// </summary>
public sealed class SteamAchievementImporter(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<DatabaseContext> databaseContextFactory,
    LapisSettingsService settings,
    AchievementSchemaWriter writer,
    ILogger<SteamAchievementImporter> logger)
{
    public const string HttpClientName = "Lapis.Steam";
    public const string ExternalIdProvider = "Steam";
    public const string Source = "Steam";

    /// <summary>The game's Steam app id, from its external ids, or null if it has none.</summary>
    public async Task<string?> GetAppIdAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await databaseContextFactory.CreateDbContextAsync(cancellationToken);

        var ids = await context.Set<GameExternalId>().AsNoTracking()
            .Where(e => e.GameId == gameId)
            .Select(e => new { e.Provider, e.ExternalId })
            .ToListAsync(cancellationToken);

        return ids
            .Where(e => string.Equals(e.Provider, ExternalIdProvider, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.ExternalId?.Trim())
            .FirstOrDefault(id => !string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit));
    }

    /// <exception cref="AchievementImportException">No key, no Steam id, or Steam refused or failed.</exception>
    public async Task<AchievementImportResult> ImportAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        var key = await settings.GetAsync(LapisSettingsService.SteamWebApiKey, cancellationToken);

        if (string.IsNullOrWhiteSpace(key))
            throw new AchievementImportException("No Steam Web API key is set. Add one under Settings, Integrations, Steam.");

        var appId = await GetAppIdAsync(gameId, cancellationToken)
            ?? throw new AchievementImportException("The game has no Steam external id. Add its Steam app id on the General page.");

        var client = httpClientFactory.CreateClient(HttpClientName);
        var url = $"https://api.steampowered.com/ISteamUserStats/GetSchemaForGame/v2/?key={Uri.EscapeDataString(key)}&appid={appId}&l=english";

        using var response = await client.GetAsync(url, cancellationToken);

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new AchievementImportException("Steam refused the Web API key. Check it under Settings, Integrations, Steam.");

        if (!response.IsSuccessStatusCode)
            throw new AchievementImportException($"Steam answered {(int)response.StatusCode} {response.ReasonPhrase} for app {appId}.");

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var schema = await JsonSerializer.DeserializeAsync<SchemaResponse>(body, cancellationToken: cancellationToken);
        var achievements = schema?.Game?.AvailableGameStats?.Achievements ?? [];

        if (achievements.Count == 0)
            throw new AchievementImportException($"Steam lists no achievements for app {appId}.");

        var cdnBaseUrls = await settings.GetSteamIconCdnBaseUrlsAsync(cancellationToken);
        var result = new AchievementImportResult { Source = Source };
        var imported = new ImportedAchievement[achievements.Count];

        await Parallel.ForEachAsync(Enumerable.Range(0, achievements.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellationToken },
            async (i, ct) =>
            {
                var a = achievements[i];
                var icon = await DownloadIconAsync(client, a.Icon, cdnBaseUrls, result, ct);
                var gray = await DownloadIconAsync(client, a.IconGray, cdnBaseUrls, result, ct);

                imported[i] = new ImportedAchievement(
                    a.Name ?? "",
                    a.DisplayName ?? a.Name ?? "",
                    string.IsNullOrWhiteSpace(a.Description) ? null : a.Description,
                    a.Hidden != 0,
                    icon,
                    gray,
                    a.Icon,
                    a.IconGray);
            });

        logger.LogInformation("Importing {Count} Steam achievements for game {GameId} (app {AppId})", imported.Length, gameId, appId);

        return await writer.WriteAsync(gameId, Source, imported, result, cancellationToken);
    }

    static readonly Regex AppIconPath = new(@"/apps/(?<app>\d+)/(?<file>[^/?#]+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The URLs to try for one schema icon: each CDN base URL with the icon's <c>{appId}/{file}</c>, in order,
    /// then the schema's own URL if it isn't already one of them.
    /// </summary>
    public static IReadOnlyList<Uri> GetIconCandidates(string? schemaUrl, IReadOnlyList<string> cdnBaseUrls)
    {
        if (string.IsNullOrWhiteSpace(schemaUrl) || !Uri.TryCreate(schemaUrl.Trim(), UriKind.Absolute, out var original))
            return [];

        var candidates = new List<Uri>();
        var match = AppIconPath.Match(original.AbsolutePath);

        if (match.Success)
        {
            foreach (var baseUrl in cdnBaseUrls)
            {
                if (Uri.TryCreate($"{baseUrl.TrimEnd('/')}/{match.Groups["app"].Value}/{match.Groups["file"].Value}", UriKind.Absolute, out var candidate)
                    && candidate.Scheme == Uri.UriSchemeHttps)
                    candidates.Add(candidate);
            }
        }

        if (original.Scheme == Uri.UriSchemeHttps && !candidates.Contains(original))
            candidates.Add(original);

        return candidates;
    }

    async Task<byte[]?> DownloadIconAsync(HttpClient client, string? url, IReadOnlyList<string> cdnBaseUrls, AchievementImportResult result, CancellationToken cancellationToken)
    {
        var candidates = GetIconCandidates(url, cdnBaseUrls);
        var failures = new List<string>();

        foreach (var uri in candidates)
        {
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > AchievementIconStore.MaxIconBytes)
                {
                    failures.Add($"{uri.Host} {(int)response.StatusCode}");
                    continue;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

                if (bytes.Length > 0 && bytes.Length <= AchievementIconStore.MaxIconBytes)
                    return bytes;

                failures.Add($"{uri.Host} returned {bytes.Length} bytes");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                failures.Add($"{uri.Host}: {ex.Message}");
            }
        }

        if (candidates.Count > 0)
        {
            var file = candidates[^1].Segments[^1];
            lock (result) result.Warnings.Add($"Could not download icon {file} ({string.Join("; ", failures)}).");
        }

        return null;
    }

    sealed class SchemaResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("game")]
        public SchemaGame? Game { get; set; }
    }

    sealed class SchemaGame
    {
        [System.Text.Json.Serialization.JsonPropertyName("availableGameStats")]
        public SchemaStats? AvailableGameStats { get; set; }
    }

    sealed class SchemaStats
    {
        [System.Text.Json.Serialization.JsonPropertyName("achievements")]
        public List<SchemaAchievement>? Achievements { get; set; }
    }

    sealed class SchemaAchievement
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("description")]
        public string? Description { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("hidden")]
        public int Hidden { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("icon")]
        public string? Icon { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("icongray")]
        public string? IconGray { get; set; }
    }
}

/// <summary>An import that can't go ahead, with a message fit to show the administrator.</summary>
public sealed class AchievementImportException(string message, Exception? inner = null) : Exception(message, inner);
