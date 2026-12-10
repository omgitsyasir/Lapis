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

/// <summary>A game on a Discover shelf or in search results.</summary>
public sealed record DiscoverItem(int AppId, string Name, string? Price, int DiscountPercent, string? FallbackImage)
{
    public string CoverUrl => SteamArt.Cover(AppId);

    public string HeaderUrl => FallbackImage ?? SteamArt.Header(AppId);
}

/// <summary>A row of games: Top Sellers, New Releases, Specials.</summary>
public sealed record DiscoverShelf(string Key, string Title, IReadOnlyList<DiscoverItem> Items);

/// <summary>A game's store page: what <c>appdetails</c> says about it.</summary>
public sealed record DiscoverAppDetails(
    int AppId,
    string Name,
    string ShortDescription,
    string Description,
    string? HeaderImage,
    string? Background,
    IReadOnlyList<string> Screenshots,
    string? MinimumRequirements,
    string? RecommendedRequirements,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres,
    string? ReleaseDate,
    string? Price,
    bool IsFree);

/// <summary>Valve's CDN artwork for an app, streamed, never stored.</summary>
public static class SteamArt
{
    private const string Base = "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/";

    public static string Cover(int appId) => $"{Base}{appId}/library_600x900.jpg";

    public static string Header(int appId) => $"{Base}{appId}/header.jpg";

    public static string Hero(int appId) => $"{Base}{appId}/library_hero.jpg";
}

/// <summary>
/// Steam's unauthenticated store API for Discover: featured shelves, search and a game's details. Responses are
/// kept in memory for a few minutes; nothing is written to disk. Every call fails soft (empty or null, logged).
/// The parsers are pure and public for tests.
/// </summary>
public sealed partial class SteamStore(IHttpClientFactory http, ILogger<SteamStore>? logger = null)
{
    public const string ClientName = "lapis-steam-store";

    private const string Store = "https://store.steampowered.com/api/";
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (DateTime At, string Json)> _cache = new();

    public string CountryCode { get; init; } = "US";

    public string Language { get; init; } = "english";

    public async Task<IReadOnlyList<DiscoverShelf>> FeaturedAsync(CancellationToken cancellationToken = default)
        => await GetAsync($"{Store}featuredcategories/?cc={CountryCode}&l={Language}", cancellationToken) is { } json ? ParseFeatured(json) : [];

    public async Task<IReadOnlyList<DiscoverItem>> SearchAsync(string term, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term))
            return [];

        var url = $"{Store}storesearch/?term={Uri.EscapeDataString(term.Trim())}&l={Language}&cc={CountryCode}";
        return await GetAsync(url, cancellationToken) is { } json ? ParseSearch(json) : [];
    }

    public async Task<DiscoverAppDetails?> DetailsAsync(int appId, CancellationToken cancellationToken = default)
        => await GetAsync($"{Store}appdetails?appids={appId}&cc={CountryCode}&l={Language}", cancellationToken) is { } json ? ParseAppDetails(json, appId) : null;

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

    /// <summary>The shelves Discover shows, in this order, with their titles.</summary>
    public static readonly IReadOnlyList<(string Key, string Title)> Shelves =
    [
        ("top_sellers", "Top Sellers"),
        ("new_releases", "New Releases"),
        ("specials", "Specials"),
    ];

    public static IReadOnlyList<DiscoverShelf> ParseFeatured(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var shelves = new List<DiscoverShelf>();

            foreach (var (key, title) in Shelves)
            {
                if (!document.RootElement.TryGetProperty(key, out var shelf) || !shelf.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;

                var parsed = new List<DiscoverItem>();
                var seen = new HashSet<int>();

                foreach (var item in items.EnumerateArray())
                {
                    // type 0 is a game or app; bundles and packages are other types
                    if (Int(item, "type") is { } type && type != 0)
                        continue;

                    if (Int(item, "id") is not { } id || id <= 0 || !seen.Add(id))
                        continue;

                    parsed.Add(new DiscoverItem(
                        id,
                        Str(item, "name") ?? $"App {id}",
                        Price(Int(item, "final_price"), Str(item, "currency"), Bool(item, "discounted")),
                        Int(item, "discount_percent") ?? 0,
                        Str(item, "header_image") ?? Str(item, "large_capsule_image")));
                }

                if (parsed.Count > 0)
                    shelves.Add(new DiscoverShelf(key, title, parsed));
            }

            return shelves;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static IReadOnlyList<DiscoverItem> ParseSearch(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return [];

            var results = new List<DiscoverItem>();

            foreach (var item in items.EnumerateArray())
            {
                if (Str(item, "type") is { } type && !string.Equals(type, "app", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (Int(item, "id") is not { } id || id <= 0)
                    continue;

                string? price = null;
                var discount = 0;

                if (item.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    var initial = Int(p, "initial");
                    var final = Int(p, "final");
                    price = Price(final, Str(p, "currency"), true);

                    if (initial is > 0 && final is { } f && f < initial)
                        discount = (int)Math.Round(100.0 * (initial.Value - f) / initial.Value);
                }

                results.Add(new DiscoverItem(id, Str(item, "name") ?? $"App {id}", price, discount, Str(item, "tiny_image")));
            }

            return results;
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

            if (!document.RootElement.TryGetProperty(appId.ToString(CultureInfo.InvariantCulture), out var entry)
                || Bool(entry, "success") != true
                || !entry.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object)
                return null;

            var screenshots = new List<string>();

            if (data.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
                foreach (var shot in shots.EnumerateArray())
                    if (Str(shot, "path_full") is { } full)
                        screenshots.Add(full);

            string? minimum = null, recommended = null;

            // An object with HTML, or [] when the game lists none
            if (data.TryGetProperty("pc_requirements", out var requirements) && requirements.ValueKind == JsonValueKind.Object)
            {
                minimum = Text(Str(requirements, "minimum"));
                recommended = Text(Str(requirements, "recommended"));
            }

            string? release = null;

            if (data.TryGetProperty("release_date", out var date) && date.ValueKind == JsonValueKind.Object)
                release = Bool(date, "coming_soon") == true ? $"Coming soon ({Str(date, "date")})".Replace(" ()", "") : Str(date, "date");

            string? price = null;
            var free = Bool(data, "is_free") == true;

            if (free)
                price = "Free";
            else if (data.TryGetProperty("price_overview", out var overview) && overview.ValueKind == JsonValueKind.Object)
                price = Str(overview, "final_formatted");

            return new DiscoverAppDetails(
                appId,
                Str(data, "name") ?? $"App {appId}",
                Text(Str(data, "short_description")) ?? "",
                Text(Str(data, "about_the_game") ?? Str(data, "detailed_description")) ?? "",
                Str(data, "header_image"),
                Str(data, "background_raw") ?? Str(data, "background"),
                screenshots,
                minimum,
                recommended,
                Strings(data, "developers"),
                Strings(data, "publishers"),
                Descriptions(data, "genres"),
                release,
                price,
                free);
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

    private static string? Price(int? cents, string? currency, bool? discounted)
    {
        if (cents is not { } value)
            return null;

        if (value == 0)
            return "Free";

        var amount = (value / 100m).ToString("0.00", CultureInfo.InvariantCulture);

        return currency?.ToUpperInvariant() switch
        {
            "USD" or null or "" => $"${amount}",
            "EUR" => $"{amount}€",
            "GBP" => $"£{amount}",
            var other => $"{amount} {other}",
        };
    }

    private static string? Str(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s ? s : null;

    private static int? Int(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
            _ => null,
        };
    }

    private static bool? Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        } : null;

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(s => s.Length > 0).ToList()
            : [];

    private static IReadOnlyList<string> Descriptions(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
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
