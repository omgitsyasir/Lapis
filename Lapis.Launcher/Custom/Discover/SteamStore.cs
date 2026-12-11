using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>A game on a Discover shelf or in search results, with its artwork as Steam names it.</summary>
public sealed record DiscoverItem(int AppId, string Name, string? Cover = null, string? Hero = null, string? Header = null)
{
    /// <summary>Portrait library art: the item's own path (newer games keep it under a hashed folder), else the plain one.</summary>
    public string CoverUrl => Cover ?? SteamArt.Cover(AppId);

    public string HeroUrl => Hero ?? SteamArt.Hero(AppId);

    public string HeaderUrl => Header ?? SteamArt.Header(AppId);

    public string LogoUrl => SteamArt.Logo(AppId);
}

/// <summary>A row of games: Most Played, a month's Top Releases.</summary>
public sealed record DiscoverShelf(string Key, string Title, IReadOnlyList<DiscoverItem> Items);

/// <summary>A game's store page: what <c>appdetails</c> says about it (no prices: Discover doesn't sell).</summary>
public sealed record DiscoverAppDetails(
    int AppId,
    string Name,
    string ShortDescription,
    string Description,
    string? HeaderImage,
    IReadOnlyList<string> Screenshots,
    string? MinimumRequirements,
    string? RecommendedRequirements,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres,
    string? ReleaseDate,
    IReadOnlyList<int> CategoryIds,
    string? DrmNotice,
    string? AccountNotice)
{
    public OverlayCompatibility Compatibility => OverlayCompatibility.From(CategoryIds, DrmNotice, AccountNotice);
}

/// <summary>Valve's CDN artwork for an app, streamed, never stored.</summary>
public static class SteamArt
{
    public const string AssetBase = "https://shared.fastly.steamstatic.com/store_item_assets/";

    private const string Apps = AssetBase + "steam/apps/";

    public static string Cover(int appId) => $"{Apps}{appId}/library_600x900.jpg";

    public static string Header(int appId) => $"{Apps}{appId}/header.jpg";

    public static string Hero(int appId) => $"{Apps}{appId}/library_hero.jpg";

    public static string Logo(int appId) => $"{Apps}{appId}/logo.png";

    /// <summary>An asset from <c>GetItems</c>: its <c>asset_url_format</c> with the file name put in.</summary>
    public static string? Asset(string? format, string? file)
        => string.IsNullOrEmpty(format) || string.IsNullOrEmpty(file) ? null : AssetBase + format.Replace("${FILENAME}", file, StringComparison.Ordinal);
}

/// <summary>
/// Steam's public, keyless web APIs for Discover: the charts (<c>ISteamChartsService</c>: most played, monthly top
/// releases), store items (<c>IStoreBrowseService/GetItems</c>: names, type and artwork, so only games are kept,
/// never hardware, DLC or soundtracks), games-only search and a game's details. Responses are kept in memory for a
/// few minutes; nothing is written to disk. Every call fails soft (empty or null, logged). The parsers are pure and
/// public for tests.
/// </summary>
public sealed partial class SteamStore(IHttpClientFactory http, ILogger<SteamStore>? logger = null)
{
    public const string ClientName = "lapis-steam-store";

    /// <summary><c>GetItems</c>' type for a game; hardware is 10, DLC 4, music 11.</summary>
    public const int GameType = 0;

    /// <summary><c>storesearch</c>'s Games category.</summary>
    public const int GamesCategory = 998;

    public const int ShelfSize = 30;

    private const string Store = "https://store.steampowered.com/api/";
    private const string Api = "https://api.steampowered.com/";
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (DateTime At, string Json)> _cache = new();

    public string CountryCode { get; init; } = "US";

    public string Language { get; init; } = "english";

    /// <summary>Most Played, then the latest two months of Top Releases; games only.</summary>
    public async Task<IReadOnlyList<DiscoverShelf>> FeaturedAsync(CancellationToken cancellationToken = default)
    {
        var mostPlayed = GetAsync($"{Api}ISteamChartsService/GetMostPlayedGames/v1/", cancellationToken);
        var releases = GetAsync($"{Api}ISteamChartsService/GetTopReleasesPages/v1/", cancellationToken);

        var played = await mostPlayed is { } playedJson ? ParseRanks(playedJson) : [];
        var pages = await releases is { } releasesJson ? ParseTopReleases(releasesJson, 2) : [];

        var rows = new List<(string Key, string Title, IReadOnlyList<int> Ids)>();

        if (played.Count > 0)
            rows.Add(("most_played", "Most Played", played));

        rows.AddRange(pages.Select((p, i) => ($"top_releases_{i}", p.Title, p.Ids)));

        var games = await GamesAsync(rows.SelectMany(r => r.Ids.Take(ShelfSize * 2)), cancellationToken);

        return rows.Select(r => BuildShelf(r.Key, r.Title, r.Ids, games)).Where(s => s.Items.Count > 0).ToList();
    }

    /// <summary>Games matching <paramref name="term"/>: the Games category, then checked against the store's types.</summary>
    public async Task<IReadOnlyList<DiscoverItem>> SearchAsync(string term, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term))
            return [];

        var url = $"{Store}storesearch/?term={Uri.EscapeDataString(term.Trim())}&l={Language}&cc={CountryCode}&category1={GamesCategory}";

        if (await GetAsync(url, cancellationToken) is not { } json)
            return [];

        var ids = ParseSearchIds(json);
        var games = await GamesAsync(ids, cancellationToken);

        return ids.Where(games.ContainsKey).Select(id => games[id]).ToList();
    }

    public async Task<DiscoverAppDetails?> DetailsAsync(int appId, CancellationToken cancellationToken = default)
        => await GetAsync($"{Store}appdetails?appids={appId}&cc={CountryCode}&l={Language}", cancellationToken) is { } json ? ParseAppDetails(json, appId) : null;

    /// <summary>The games among <paramref name="appIds"/> with their artwork paths (hardware, DLC and software dropped).</summary>
    public Task<IReadOnlyDictionary<int, DiscoverItem>> ItemsAsync(IEnumerable<int> appIds, CancellationToken cancellationToken = default)
        => GamesAsync(appIds, cancellationToken);

    /// <summary>The games among <paramref name="appIds"/>, from <c>GetItems</c> in batches.</summary>
    private async Task<IReadOnlyDictionary<int, DiscoverItem>> GamesAsync(IEnumerable<int> appIds, CancellationToken cancellationToken)
    {
        var games = new Dictionary<int, DiscoverItem>();

        foreach (var batch in appIds.Distinct().Chunk(50))
            if (await GetAsync(ItemsUrl(batch), cancellationToken) is { } json)
                foreach (var (id, item) in ParseStoreItems(json))
                    games[id] = item;

        return games;
    }

    private string ItemsUrl(IEnumerable<int> appIds)
    {
        var request = JsonSerializer.Serialize(new
        {
            ids = appIds.Select(id => new { appid = id }),
            context = new { language = Language, country_code = CountryCode },
            data_request = new { include_assets = true },
        });

        return $"{Api}IStoreBrowseService/GetItems/v1/?input_json={Uri.EscapeDataString(request)}";
    }

    private async Task<string?> GetAsync(string url, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(url, out var hit) && DateTime.UtcNow - hit.At < CacheFor)
            return hit.Json;

        try
        {
            using var client = http.CreateClient(ClientName);
            client.Timeout = TimeSpan.FromSeconds(15);

            using var response = await client.GetAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger?.LogWarning("[Discover] Steam answered {Status} for {Url}", (int)response.StatusCode, url);
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            _cache[url] = (DateTime.UtcNow, json);
            return json;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Discover] Steam couldn't be reached");
            return null;
        }
    }

    /// <summary>A shelf of <paramref name="ids"/> in their order, keeping only games, at most <see cref="ShelfSize"/>.</summary>
    public static DiscoverShelf BuildShelf(string key, string title, IEnumerable<int> ids, IReadOnlyDictionary<int, DiscoverItem> games)
        => new(key, title, ids.Distinct().Where(games.ContainsKey).Select(id => games[id]).Take(ShelfSize).ToList());

    /// <summary>The AppIDs of a chart (<c>GetMostPlayedGames</c>, <c>GetGamesByConcurrentPlayers</c>), in rank order.</summary>
    public static IReadOnlyList<int> ParseRanks(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (!Get(document.RootElement, "response", out var response) || !Get(response, "ranks", out var ranks) || ranks.ValueKind != JsonValueKind.Array)
                return [];

            return ranks.EnumerateArray()
                .Select(r => (Rank: Int(r, "rank") ?? int.MaxValue, Id: Int(r, "appid")))
                .Where(r => r.Id is > 0)
                .OrderBy(r => r.Rank)
                .Select(r => r.Id!.Value)
                .Distinct()
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The newest <paramref name="pages"/> months of <c>GetTopReleasesPages</c>, as Valve orders them (newest first).</summary>
    public static IReadOnlyList<(string Title, IReadOnlyList<int> Ids)> ParseTopReleases(string json, int pages)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (!Get(document.RootElement, "response", out var response) || !Get(response, "pages", out var list) || list.ValueKind != JsonValueKind.Array)
                return [];

            var found = new List<(string, IReadOnlyList<int>)>();

            foreach (var page in list.EnumerateArray())
            {
                if (found.Count >= pages)
                    break;

                if (!Get(page, "item_ids", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;

                var ids = items.EnumerateArray().Select(i => Int(i, "appid")).OfType<int>().Where(i => i > 0).Distinct().ToList();

                if (ids.Count > 0)
                    found.Add((Str(page, "name") ?? "Top Releases", ids));
            }

            return found;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The games in a <c>GetItems</c> answer (visible, type 0), with their artwork.</summary>
    public static IReadOnlyDictionary<int, DiscoverItem> ParseStoreItems(string json)
    {
        var games = new Dictionary<int, DiscoverItem>();

        try
        {
            using var document = JsonDocument.Parse(json);

            if (!Get(document.RootElement, "response", out var response) || !Get(response, "store_items", out var items) || items.ValueKind != JsonValueKind.Array)
                return games;

            foreach (var item in items.EnumerateArray())
            {
                if (Int(item, "type") != GameType || Bool(item, "visible") == false || Int(item, "success") is { } success && success != 1)
                    continue;

                if ((Int(item, "appid") ?? Int(item, "id")) is not { } id || id <= 0 || Str(item, "name") is not { } name)
                    continue;

                string? cover = null, hero = null, header = null;

                if (Get(item, "assets", out var assets) && assets.ValueKind == JsonValueKind.Object)
                {
                    var format = Str(assets, "asset_url_format");
                    cover = SteamArt.Asset(format, Str(assets, "library_capsule"));
                    hero = SteamArt.Asset(format, Str(assets, "library_hero"));
                    header = SteamArt.Asset(format, Str(assets, "header"));
                }

                games[id] = new DiscoverItem(id, name, cover, hero, header);
            }
        }
        catch (JsonException)
        {
        }

        return games;
    }

    /// <summary>The apps in a <c>storesearch</c> answer, in its order (still to be checked against the store's types).</summary>
    public static IReadOnlyList<int> ParseSearchIds(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (!Get(document.RootElement, "items", out var items) || items.ValueKind != JsonValueKind.Array)
                return [];

            return items.EnumerateArray()
                .Where(i => Str(i, "type") is not { } type || string.Equals(type, "app", StringComparison.OrdinalIgnoreCase))
                .Select(i => Int(i, "id"))
                .OfType<int>()
                .Where(id => id > 0)
                .Distinct()
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static DiscoverAppDetails? ParseAppDetails(string json, int appId)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (!Get(document.RootElement, appId.ToString(CultureInfo.InvariantCulture), out var entry)
                || Bool(entry, "success") != true
                || !Get(entry, "data", out var data)
                || data.ValueKind != JsonValueKind.Object)
                return null;

            var screenshots = new List<string>();

            if (Get(data, "screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
                foreach (var shot in shots.EnumerateArray())
                    if (Str(shot, "path_full") is { } full)
                        screenshots.Add(full);

            string? minimum = null, recommended = null;

            // An object with HTML, or [] when the game lists none
            if (Get(data, "pc_requirements", out var requirements) && requirements.ValueKind == JsonValueKind.Object)
            {
                minimum = Text(Str(requirements, "minimum"));
                recommended = Text(Str(requirements, "recommended"));
            }

            string? release = null;

            if (Get(data, "release_date", out var date) && date.ValueKind == JsonValueKind.Object)
                release = Bool(date, "coming_soon") == true ? $"Coming soon ({Str(date, "date")})".Replace(" ()", "") : Str(date, "date");

            var categories = new List<int>();

            if (Get(data, "categories", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var category in list.EnumerateArray())
                    if (Int(category, "id") is { } id)
                        categories.Add(id);

            return new DiscoverAppDetails(
                appId,
                Str(data, "name") ?? $"App {appId}",
                Text(Str(data, "short_description")) ?? "",
                Text(Str(data, "about_the_game") ?? Str(data, "detailed_description")) ?? "",
                Str(data, "header_image"),
                screenshots,
                minimum,
                recommended,
                Strings(data, "developers"),
                Strings(data, "publishers"),
                Descriptions(data, "genres"),
                release,
                categories,
                Text(Str(data, "drm_notice")),
                Text(Str(data, "ext_user_account_notice")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Store HTML as plain text: line breaks and list items kept, tags dropped, entities decoded.</summary>
    public static string? Text(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return null;

        var text = LineBreak().Replace(html, "\n");
        text = ListItem().Replace(text, "\n• ");
        text = Tag().Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = BlankLines().Replace(text, "\n\n");
        text = string.Join('\n', text.Split('\n').Select(l => l.Trim()));

        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>A property, when <paramref name="element"/> is an object that has it (Steam sends [] for empty objects).</summary>
    private static bool Get(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
            return true;

        value = default;
        return false;
    }

    private static string? Str(JsonElement element, string name)
        => Get(element, name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s ? s : null;

    private static int? Int(JsonElement element, string name)
    {
        if (!Get(element, name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
            _ => null,
        };
    }

    private static bool? Bool(JsonElement element, string name)
        => Get(element, name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        } : null;

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
        => Get(element, name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(s => s.Length > 0).ToList()
            : [];

    private static IReadOnlyList<string> Descriptions(JsonElement element, string name)
        => Get(element, name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(v => Str(v, "description")).OfType<string>().ToList()
            : [];

    [GeneratedRegex(@"<\s*br\s*/?\s*>|</\s*(p|div|h\d|ul|ol)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"<\s*li[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\n\s*\n\s*(\n\s*)+")]
    private static partial Regex BlankLines();
}
