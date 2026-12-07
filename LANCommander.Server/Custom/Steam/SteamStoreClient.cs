using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LANCommander.SDK.Enums;
using LANCommander.Server.Custom.Achievements;
using ZiggyCreatures.Caching.Fusion;

namespace LANCommander.Server.Custom.Steam;

/// <summary>One Steam store search hit.</summary>
public sealed record SteamStoreSearchHit(string AppId, string Name, bool Windows, bool Mac, bool Linux, string? TinyImage);

/// <summary>A piece of Steam store media: where it is and what it is.</summary>
public sealed record SteamMediaAsset(MediaType Type, string Url, string MimeType, string Label, string? ThumbnailUrl = null, string? Resolution = null, string? Name = null);

/// <summary>
/// Reads the public Steam store (no key): search (<c>api/storesearch</c>), app details (<c>api/appdetails</c>,
/// cached for a few minutes) and the CDN's well-known library assets. Shared by the Steam metadata provider,
/// the Steam media search and the Steam store import.
/// </summary>
public sealed class SteamStoreClient(IHttpClientFactory httpClientFactory, IFusionCache cache, ILogger<SteamStoreClient> logger)
{
    /// <summary>Where Steam serves an app's store assets, newest layout first.</summary>
    internal static readonly string[] CdnRoots =
    [
        "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{0}/",
        "https://cdn.akamai.steamstatic.com/steam/apps/{0}/",
    ];

    /// <summary>The well-known file names for each kind of library asset, preferred first.</summary>
    internal static readonly IReadOnlyDictionary<MediaType, (string Label, string[] Files)> LibraryAssets = new Dictionary<MediaType, (string, string[])>
    {
        [MediaType.Cover] = ("Cover", ["library_600x900_2x.jpg", "library_600x900.jpg"]),
        [MediaType.Background] = ("Hero", ["library_hero.jpg"]),
        [MediaType.Logo] = ("Logo", ["logo.png"]),
        [MediaType.Grid] = ("Header", ["header.jpg", "capsule_616x353.jpg"]),
    };

    static readonly TimeSpan DetailsCacheDuration = TimeSpan.FromMinutes(10);

    HttpClient Client => httpClientFactory.CreateClient(SteamAchievementImporter.HttpClientName);

    /// <summary>A numeric Steam app id from the text, or null: a bare number or a store URL.</summary>
    public static string? ParseAppId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        text = text.Trim();

        if (text.All(char.IsAsciiDigit) && text.Length is > 0 and <= 10)
            return text;

        var match = System.Text.RegularExpressions.Regex.Match(text, @"store\.steampowered\.com/app/(\d{1,10})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return match.Success ? match.Groups[1].Value : null;
    }

    public async Task<IReadOnlyList<SteamStoreSearchHit>> SearchAsync(string term, CancellationToken cancellationToken = default)
    {
        var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&l=english&cc=US";

        using var response = await Client.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await JsonSerializer.DeserializeAsync<StoreSearchResponse>(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

        return (result?.Items ?? [])
            .Where(i => i.Id > 0 && !string.IsNullOrWhiteSpace(i.Name))
            .Select(i => new SteamStoreSearchHit(
                i.Id.ToString(CultureInfo.InvariantCulture),
                i.Name!,
                i.Platforms?.Windows ?? false,
                i.Platforms?.Mac ?? false,
                i.Platforms?.Linux ?? false,
                i.TinyImage))
            .ToList();
    }

    /// <summary>The app's store details, or null if Steam has none (unknown id, region-locked, removed).</summary>
    internal async Task<SteamStoreImporter.AppDetails?> GetAppDetailsAsync(string appId, CancellationToken cancellationToken = default)
    {
        return await cache.GetOrSetAsync<SteamStoreImporter.AppDetails?>($"Lapis/Steam/AppDetails/{appId}", async ct =>
        {
            using var response = await Client.GetAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&l=english&cc=US", ct);
            response.EnsureSuccessStatusCode();

            return SteamStoreImporter.ParseAppDetails(await response.Content.ReadAsByteArrayAsync(ct), appId);
        }, DetailsCacheDuration, cancellationToken);
    }

    /// <summary>The first of the asset's well-known URLs that the CDN serves as an image, or null.</summary>
    public async Task<string?> FindLibraryAssetAsync(string appId, MediaType type, CancellationToken cancellationToken = default)
    {
        if (!LibraryAssets.TryGetValue(type, out var asset))
            return null;

        foreach (var url in LibraryAssetUrls(appId, asset.Files))
        {
            if (await ExistsAsync(url, "image/", cancellationToken))
                return url;
        }

        return null;
    }

    internal static IEnumerable<string> LibraryAssetUrls(string appId, IEnumerable<string> files) =>
        files.SelectMany(file => CdnRoots.Select(root => string.Format(CultureInfo.InvariantCulture, root, appId) + file));

    /// <summary>
    /// Every piece of media the store has for the app, of the asked types: library assets (checked on the CDN),
    /// screenshots and trailers (from app details).
    /// </summary>
    public async Task<IReadOnlyList<SteamMediaAsset>> GetMediaAsync(string appId, IReadOnlyCollection<MediaType> types, CancellationToken cancellationToken = default)
    {
        var assets = new List<SteamMediaAsset>();

        var library = types.Where(LibraryAssets.ContainsKey)
            .Select(async type => (type, url: await FindLibraryAssetAsync(appId, type, cancellationToken)))
            .ToList();

        SteamStoreImporter.AppDetails? details = null;

        if (types.Contains(MediaType.Screenshot) || types.Contains(MediaType.Video))
        {
            try
            {
                details = await GetAppDetailsAsync(appId, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not read the Steam store details of app {AppId}", appId);
            }
        }

        foreach (var (type, url) in await Task.WhenAll(library))
        {
            if (url != null)
                assets.Add(new SteamMediaAsset(type, url, MimeTypeOf(url), LibraryAssets[type].Label));
        }

        if (types.Contains(MediaType.Screenshot))
        {
            var n = 0;

            foreach (var screenshot in details?.Screenshots ?? [])
            {
                if (string.IsNullOrWhiteSpace(screenshot.PathFull))
                    continue;

                n++;
                assets.Add(new SteamMediaAsset(MediaType.Screenshot, screenshot.PathFull, MimeTypeOf(screenshot.PathFull), $"Screenshot {n}", screenshot.PathFull));
            }
        }

        if (types.Contains(MediaType.Video))
        {
            foreach (var movie in details?.Movies ?? [])
                assets.AddRange(GetTrailerVariants(movie));
        }

        return assets;
    }

    /// <summary>
    /// A trailer's playable files, best first: <c>mp4</c> max and 480p, then <c>webm</c>; when Steam only lists
    /// adaptive streams, the HLS playlist (playable by the launcher's VLC, and by browsers with HLS support).
    /// </summary>
    internal static IEnumerable<SteamMediaAsset> GetTrailerVariants(SteamStoreImporter.AppMovie movie)
    {
        var name = string.IsNullOrWhiteSpace(movie.Name) ? $"Trailer {movie.Id}" : movie.Name.Trim();
        var found = false;

        foreach (var (files, mime) in new[] { (movie.Mp4, "video/mp4"), (movie.Webm, "video/webm") })
        {
            if (files == null)
                continue;

            foreach (var (quality, label) in new[] { ("max", "Max"), ("480", "480p") })
            {
                if (files.TryGetValue(quality, out var url) && IsHttps(url))
                {
                    found = true;
                    yield return new SteamMediaAsset(MediaType.Video, url, mime, name, movie.Thumbnail, label, name);
                }
            }

            if (found)
                yield break;
        }

        if (IsHttps(movie.HlsH264))
            yield return new SteamMediaAsset(MediaType.Video, movie.HlsH264!, "application/vnd.apple.mpegurl", name, movie.Thumbnail, "HLS", name);
    }

    async Task<bool> ExistsAsync(string url, string mimePrefix, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            return response.IsSuccessStatusCode
                && response.Content.Headers.ContentType?.MediaType?.StartsWith(mimePrefix, StringComparison.OrdinalIgnoreCase) != false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    internal static string MimeTypeOf(string url) => Path.GetExtension(url.Split('?', 2)[0]).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        _ => "image/jpeg",
    };

    static bool IsHttps(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Whether a URL is on one of Steam's own hosts, so the server may send clients to it.</summary>
    public static bool IsSteamHost(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        var host = uri.Host;

        return host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("steamcdn-a.akamaihd.net", StringComparison.OrdinalIgnoreCase);
    }

    sealed class StoreSearchResponse
    {
        [JsonPropertyName("items")]
        public List<StoreSearchItem>? Items { get; set; }
    }

    sealed class StoreSearchItem
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("tiny_image")]
        public string? TinyImage { get; set; }

        [JsonPropertyName("platforms")]
        public SteamStoreImporter.AppPlatforms? Platforms { get; set; }
    }
}
