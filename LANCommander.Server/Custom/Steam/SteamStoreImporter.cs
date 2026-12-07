using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LANCommander.SDK.Enums;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Data;
using LANCommander.Server.Data.Models;
using LANCommander.Server.Services;
using LANCommander.Server.Services.Extensions;
using Microsoft.EntityFrameworkCore;
using ZiggyCreatures.Caching.Fusion;

namespace LANCommander.Server.Custom.Steam;

/// <summary>How store trailers are added to a game's media.</summary>
public enum SteamTrailerMode
{
    None,

    /// <summary>
    /// A Video media record pointing at Steam's file, with nothing stored on the server: its stream and
    /// download URLs redirect to Steam (<see cref="SteamLinkedMediaRedirect"/>).
    /// </summary>
    Link,

    /// <summary>Downloaded into the server's media storage like an uploaded video (can be hundreds of MB).</summary>
    Download,
}

/// <summary>What to fetch from the Steam store.</summary>
public sealed class SteamStoreImportOptions
{
    /// <summary>Cover, background and logo together (the Lapis tab's single checkbox).</summary>
    public bool Artwork
    {
        get => Cover && Background && Logo;
        set => Cover = Background = Logo = value;
    }

    /// <summary><c>library_600x900_2x</c>, else <c>library_600x900</c>.</summary>
    public bool Cover { get; set; } = true;

    /// <summary><c>library_hero</c>.</summary>
    public bool Background { get; set; } = true;

    /// <summary><c>logo.png</c>.</summary>
    public bool Logo { get; set; } = true;

    /// <summary><c>header.jpg</c>, else <c>capsule_616x353</c>, as the Grid image.</summary>
    public bool Grid { get; set; }

    public bool Screenshots { get; set; } = true;

    public int MaxScreenshots { get; set; } = 10;

    public SteamTrailerMode Trailers { get; set; } = SteamTrailerMode.None;

    public int MaxTrailers { get; set; } = 3;

    /// <summary>Fill description, release date, developers, publishers and genres where the game has none.</summary>
    public bool FillEmptyMetadata { get; set; } = true;
}

public sealed class SteamStoreImportResult
{
    public List<string> Saved { get; } = [];
    public List<string> MetadataFilled { get; } = [];
    public List<string> Warnings { get; } = [];

    public string Summary =>
        (Saved.Count > 0 ? $"Saved {string.Join(", ", Saved)}" : "No artwork saved")
        + (MetadataFilled.Count > 0 ? $"; filled {string.Join(", ", MetadataFilled)}" : "")
        + (Warnings.Count > 0 ? $"; {Warnings.Count} warning(s)" : "");
}

/// <summary>
/// Fetches a game's official Steam store artwork (and, if asked, trailers) from the Steam CDN into its media (upstream's
/// <c>Media</c>, the same library the Media section edits), and fills empty metadata from
/// <c>store.steampowered.com/api/appdetails</c>. Uses the game's <c>Steam</c> external id; needs no key.
/// </summary>
public sealed partial class SteamStoreImporter(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<DatabaseContext> databaseContextFactory,
    MediaService mediaService,
    SteamAchievementImporter steamIds,
    SteamStoreClient store,
    SteamTrailerRemuxer remuxer,
    MediaToolService mediaTools,
    IFusionCache cache,
    ILogger<SteamStoreImporter> logger)
{
    public const int MaxImageBytes = 25 * 1024 * 1024;

    /// <summary>Downloaded trailers larger than this are skipped.</summary>
    public const long MaxVideoBytes = 2L * 1024 * 1024 * 1024;

    /// <exception cref="AchievementImportException">The game has no Steam id.</exception>
    public async Task<SteamStoreImportResult> ImportAsync(Guid gameId, SteamStoreImportOptions options, CancellationToken cancellationToken = default)
    {
        var appId = await steamIds.GetAppIdAsync(gameId, cancellationToken)
            ?? throw new AchievementImportException("The game has no Steam external id. Add its Steam app id on the General page.");

        return await ImportAsync(gameId, appId, options, cancellationToken);
    }

    /// <summary>Imports from the given Steam app, whether or not the game has it as an external id (the metadata lookup).</summary>
    public async Task<SteamStoreImportResult> ImportAsync(Guid gameId, string appId, SteamStoreImportOptions options, CancellationToken cancellationToken = default)
    {
        var client = httpClientFactory.CreateClient(SteamAchievementImporter.HttpClientName);
        var result = new SteamStoreImportResult();

        AppDetails? details = null;

        if (options.Screenshots || options.FillEmptyMetadata || options.Trailers != SteamTrailerMode.None)
        {
            try
            {
                details = await store.GetAppDetailsAsync(appId, cancellationToken);

                if (details == null)
                    result.Warnings.Add($"The Steam store has no details for app {appId}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                result.Warnings.Add($"Could not read the Steam store details: {ex.Message}");
            }
        }

        var existing = (await mediaService
                .Include(m => m.StorageLocation)
                .GetAsync(m => m.GameId == gameId))
            .ToList();

        foreach (var (type, wanted) in new[] { (MediaType.Cover, options.Cover), (MediaType.Background, options.Background), (MediaType.Logo, options.Logo), (MediaType.Grid, options.Grid) })
        {
            if (wanted)
            {
                var (label, files) = SteamStoreClient.LibraryAssets[type];
                await SaveSingleAsync(client, gameId, appId, type, label, files, existing, result, cancellationToken);
            }
        }

        if (options.Screenshots && details?.Screenshots is { Count: > 0 } screenshots)
            await SaveScreenshotsAsync(client, gameId, screenshots, Math.Clamp(options.MaxScreenshots, 0, 50), existing, result, cancellationToken);

        if (options.Trailers != SteamTrailerMode.None)
        {
            if (details?.Movies is { Count: > 0 } movies)
                await SaveTrailersAsync(client, gameId, movies, options.Trailers, Math.Clamp(options.MaxTrailers, 0, 20), existing, result, cancellationToken);
            else if (details != null)
                result.Warnings.Add("The Steam store lists no trailers for this app.");
        }

        if (options.FillEmptyMetadata && details != null)
            await FillMetadataAsync(gameId, details, result, cancellationToken);

        await cache.ExpireGameCacheAsync(gameId);

        logger.LogInformation("Steam store import for game {GameId} (app {AppId}): {Summary}", gameId, appId, result.Summary);

        return result;
    }

    async Task SaveSingleAsync(HttpClient client, Guid gameId, string appId, MediaType type, string label, string[] fileNames,
        List<Media> existing, SteamStoreImportResult result, CancellationToken cancellationToken)
    {
        foreach (var url in SteamStoreClient.LibraryAssetUrls(appId, fileNames))
        {
            var image = await DownloadAsync(client, url, cancellationToken);

            if (image == null)
                continue;

            // Cover, background, logo and grid are one of each, as the Media section treats them: replace it
            var current = existing.FirstOrDefault(m => m.Type == type);

            using var stream = new MemoryStream(image.Value.Bytes);

            if (current != null)
            {
                current.SourceUrl = url;
                current.MimeType = image.Value.MimeType;
                await mediaService.WriteToFileAsync(current, stream, overwrite: true);
            }
            else
            {
                existing.Add(await mediaService.WriteToFileAsync(await NewMediaAsync(gameId, type, url, image.Value.MimeType, 0), stream));
            }

            result.Saved.Add(label);
            return;
        }

        result.Warnings.Add($"Steam has no {label.ToLowerInvariant()} ({string.Join(" or ", fileNames)}) for this app.");
    }

    async Task SaveScreenshotsAsync(HttpClient client, Guid gameId, List<AppScreenshot> screenshots, int max,
        List<Media> existing, SteamStoreImportResult result, CancellationToken cancellationToken)
    {
        var known = existing.Where(m => m.SourceUrl != null).Select(m => StripQuery(m.SourceUrl!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sortOrder = existing.Where(m => m.Type == MediaType.Screenshot).Select(m => m.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        var saved = 0;

        foreach (var url in screenshots.Select(s => s.PathFull).OfType<string>().Take(max))
        {
            // Already fetched on an earlier run
            if (known.Contains(StripQuery(url)))
                continue;

            var image = await DownloadAsync(client, url, cancellationToken);

            if (image == null)
            {
                result.Warnings.Add($"Could not download screenshot {url}.");
                continue;
            }

            using var stream = new MemoryStream(image.Value.Bytes);
            await mediaService.WriteToFileAsync(await NewMediaAsync(gameId, MediaType.Screenshot, url, image.Value.MimeType, sortOrder++), stream);
            saved++;
        }

        if (saved > 0)
            result.Saved.Add($"{saved} screenshot{(saved == 1 ? "" : "s")}");
    }

    /// <summary>
    /// Adds the store's trailers, highlighted ones first: linked (a record whose stream redirects to Steam) or
    /// downloaded. A trailer already added from the same URL is skipped.
    /// </summary>
    async Task SaveTrailersAsync(HttpClient client, Guid gameId, List<AppMovie> movies, SteamTrailerMode mode, int max,
        List<Media> existing, SteamStoreImportResult result, CancellationToken cancellationToken)
    {
        var known = existing.Where(m => m.SourceUrl != null).Select(m => StripQuery(m.SourceUrl!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sortOrder = existing.Where(m => m.Type is MediaType.Screenshot or MediaType.Video).Select(m => m.SortOrder).DefaultIfEmpty(-1).Max() + 1;
        var saved = 0;

        foreach (var movie in movies.OrderByDescending(m => m.Highlight).Take(max))
        {
            var variants = SteamStoreClient.GetTrailerVariants(movie).ToList();

            var trailer = variants.FirstOrDefault();

            if (trailer == null)
            {
                result.Warnings.Add($"Trailer \"{movie.Name}\" has no playable stream.");
                continue;
            }

            if (variants.Any(v => known.Contains(StripQuery(v.Url))))
                continue;

            if (trailer.Url.Length > 2048)
            {
                result.Warnings.Add($"Trailer \"{trailer.Name}\": its URL is too long to store.");
                continue;
            }

            try
            {
                var media = await NewMediaAsync(gameId, MediaType.Video, trailer.Url, trailer.MimeType, sortOrder);
                media.Name = trailer.Name is { Length: > 64 } name ? name[..64] : trailer.Name;

                if (mode == SteamTrailerMode.Link)
                {
                    media.FileId = Guid.NewGuid();
                    existing.Add(await mediaService.AddAsync(media));
                }
                else if (SteamTrailerRemuxer.IsHls(trailer.Url))
                {
                    // Steam serves trailers as HLS only: remux the best variant into one MP4
                    if (await SteamTrailerRemuxer.FindFfmpegAsync(mediaTools) is not { } ffmpeg)
                    {
                        result.Warnings.Add($"Trailer \"{trailer.Name}\" is a stream; install ffmpeg (Settings, Media tools) to download it, or link it instead.");
                        continue;
                    }

                    var temp = Path.Combine(Path.GetTempPath(), $"lapis-trailer-{Guid.NewGuid():N}.mp4");

                    try
                    {
                        await remuxer.RemuxToFileAsync(ffmpeg, trailer.Url, temp, cancellationToken);

                        if (new FileInfo(temp).Length > MaxVideoBytes)
                        {
                            result.Warnings.Add($"Trailer \"{trailer.Name}\" is larger than 2 GB; skipped.");
                            continue;
                        }

                        media.MimeType = "video/mp4";

                        await using var file = File.OpenRead(temp);
                        existing.Add(await mediaService.WriteToFileAsync(media, file));
                    }
                    finally
                    {
                        try { File.Delete(temp); } catch (IOException) { }
                    }
                }
                else
                {
                    using var response = await client.GetAsync(trailer.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                    if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxVideoBytes)
                    {
                        result.Warnings.Add($"Could not download trailer \"{trailer.Name}\" ({(int)response.StatusCode}).");
                        continue;
                    }

                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    existing.Add(await mediaService.WriteToFileAsync(media, stream));
                }

                known.Add(StripQuery(trailer.Url));
                sortOrder++;
                saved++;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                result.Warnings.Add($"Could not add trailer \"{trailer.Name}\": {ex.Message}");
            }
        }

        if (saved > 0)
            result.Saved.Add($"{saved} trailer{(saved == 1 ? "" : "s")} ({(mode == SteamTrailerMode.Link ? "linked" : "downloaded")})");
    }

    async Task<Media> NewMediaAsync(Guid gameId, MediaType type, string url, string mimeType, int sortOrder)
    {
        var location = await mediaService.GetDefaultStorageLocationAsync()
            ?? throw new InvalidOperationException("The server has no default media storage location.");

        return new Media
        {
            GameId = gameId,
            Type = type,
            SourceUrl = url.Length <= 2048 ? url : null,
            MimeType = mimeType,
            StorageLocation = location,
            StorageLocationId = location.Id,
            Crc32 = string.Empty,
            SortOrder = sortOrder,
        };
    }

    async Task FillMetadataAsync(Guid gameId, AppDetails details, SteamStoreImportResult result, CancellationToken cancellationToken)
    {
        await using var context = await databaseContextFactory.CreateDbContextAsync(cancellationToken);

        var game = await context.Set<Game>()
            .Include(g => g.Developers)
            .Include(g => g.Publishers)
            .Include(g => g.Genres)
            .AsSplitQuery()
            .FirstOrDefaultAsync(g => g.Id == gameId, cancellationToken);

        if (game == null)
            return;

        if (string.IsNullOrWhiteSpace(game.Description) && Describe(details) is { } description)
        {
            game.Description = description;
            result.MetadataFilled.Add("description");
        }

        if (game.ReleasedOn == null && ParseReleaseDate(details.ReleaseDate?.Date) is { } released)
        {
            game.ReleasedOn = released;
            result.MetadataFilled.Add("release date");
        }

        if (game.Developers is not { Count: > 0 } && Names(details.Developers) is { Count: > 0 } developers)
        {
            game.Developers = await FindOrCreateAsync<Company>(context, developers, cancellationToken);
            result.MetadataFilled.Add("developers");
        }

        if (game.Publishers is not { Count: > 0 } && Names(details.Publishers) is { Count: > 0 } publishers)
        {
            game.Publishers = await FindOrCreateAsync<Company>(context, publishers, cancellationToken);
            result.MetadataFilled.Add("publishers");
        }

        if (game.Genres is not { Count: > 0 } && Names(details.Genres?.Select(g => g.Description)) is { Count: > 0 } genres)
        {
            game.Genres = await FindOrCreateAsync<Genre>(context, genres, cancellationToken);
            result.MetadataFilled.Add("genres");
        }

        if (result.MetadataFilled.Count > 0)
            await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The taxonomy entries with these names, matched ignoring case, adding those that don't exist.</summary>
    static async Task<List<T>> FindOrCreateAsync<T>(DatabaseContext context, IReadOnlyList<string> names, CancellationToken cancellationToken)
        where T : BaseTaxonomyModel, new()
    {
        var lowered = names.Select(n => n.ToLowerInvariant()).ToList();

        var found = await context.Set<T>()
            .Where(t => lowered.Contains(t.Name.ToLower()))
            .ToListAsync(cancellationToken);

        var entries = new List<T>();

        foreach (var name in names)
        {
            var entry = found.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                entry = new T { Id = Guid.NewGuid(), Name = name };
                context.Set<T>().Add(entry);
                found.Add(entry);
            }

            if (!entries.Contains(entry))
                entries.Add(entry);
        }

        return entries;
    }

    async Task<(byte[] Bytes, string MimeType)?> DownloadAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode
                || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true
                || response.Content.Headers.ContentLength > MaxImageBytes)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

            return bytes.Length is > 0 and <= MaxImageBytes
                ? (bytes, response.Content.Headers.ContentType!.MediaType!)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Could not download {Url}", url);
            return null;
        }
    }

    /// <summary>The <c>data</c> of an appdetails response, or null if Steam reports no success.</summary>
    internal static AppDetails? ParseAppDetails(byte[] json, string appId)
    {
        var response = JsonSerializer.Deserialize<Dictionary<string, AppDetailsEnvelope>>(json);

        return response != null && response.TryGetValue(appId, out var envelope) && envelope.Success ? envelope.Data : null;
    }

    /// <summary>The short description, else the "about" text, as plain text.</summary>
    internal static string? Describe(AppDetails details)
    {
        var text = !string.IsNullOrWhiteSpace(details.ShortDescription) ? details.ShortDescription : details.AboutTheGame;

        if (string.IsNullOrWhiteSpace(text))
            return null;

        text = BreakTag().Replace(text, "\n");
        text = Tag().Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = BlankLines().Replace(text, "\n\n").Trim();

        return text.Length == 0 ? null : text;
    }

    /// <summary>Steam's release date ("21 Aug, 2012", "Aug 21, 2012", "2012"), as UTC midnight; null for "Coming soon" and the like.</summary>
    internal static DateTime? ParseReleaseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string[] formats = ["d MMM, yyyy", "MMM d, yyyy", "d MMMM, yyyy", "MMMM d, yyyy", "d MMM yyyy", "MMM yyyy", "MMMM yyyy", "yyyy"];

        return DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            ? DateTime.SpecifyKind(date.Date, DateTimeKind.Utc)
            : null;
    }

    static List<string> Names(IEnumerable<string?>? values) =>
        values?.Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .Where(v => v.Length <= 255)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

    static string StripQuery(string url) => url.Split('?', 2)[0];

    [GeneratedRegex(@"<br\s*/?>|</p>|</li>|</h\d>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    internal sealed class AppDetailsEnvelope
    {
        [System.Text.Json.Serialization.JsonPropertyName("success")]
        public bool Success { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("data")]
        public AppDetails? Data { get; set; }
    }

    internal sealed class AppDetails
    {
        [System.Text.Json.Serialization.JsonPropertyName("type")]
        public string? Type { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("steam_appid")]
        public long SteamAppId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("header_image")]
        public string? HeaderImage { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("platforms")]
        public AppPlatforms? Platforms { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("categories")]
        public List<AppCategory>? Categories { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("movies")]
        public List<AppMovie>? Movies { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("short_description")]
        public string? ShortDescription { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("about_the_game")]
        public string? AboutTheGame { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("release_date")]
        public AppReleaseDate? ReleaseDate { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("developers")]
        public List<string>? Developers { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("publishers")]
        public List<string>? Publishers { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("genres")]
        public List<AppGenre>? Genres { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("screenshots")]
        public List<AppScreenshot>? Screenshots { get; set; }
    }

    internal sealed class AppReleaseDate
    {
        [System.Text.Json.Serialization.JsonPropertyName("date")]
        public string? Date { get; set; }
    }

    internal sealed class AppGenre
    {
        [System.Text.Json.Serialization.JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    internal sealed class AppPlatforms
    {
        [System.Text.Json.Serialization.JsonPropertyName("windows")]
        public bool Windows { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("mac")]
        public bool Mac { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("linux")]
        public bool Linux { get; set; }
    }

    internal sealed class AppCategory
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public int Id { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    /// <summary>
    /// A store trailer. Older entries carry <c>mp4</c>/<c>webm</c> files (<c>480</c> and <c>max</c>); newer ones
    /// only adaptive streams (<c>hls_h264</c>, <c>dash_h264</c>, <c>dash_av1</c>).
    /// </summary>
    internal sealed class AppMovie
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public long Id { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("thumbnail")]
        public string? Thumbnail { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("mp4")]
        public Dictionary<string, string>? Mp4 { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("webm")]
        public Dictionary<string, string>? Webm { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("hls_h264")]
        public string? HlsH264 { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("highlight")]
        public bool Highlight { get; set; }
    }

    internal sealed class AppScreenshot
    {
        [System.Text.Json.Serialization.JsonPropertyName("path_full")]
        public string? PathFull { get; set; }
    }
}
