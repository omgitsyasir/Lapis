using System.Collections.Generic;
using System.Linq;
using Lapis.Launcher.Custom.Discover;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>Discover: Steam's charts, store items (games only), search, app details and overlay compatibility.</summary>
public class DiscoverTests
{
    private const string StoreItems = """
        { "response": { "store_items": [
          { "item_type": 0, "id": 730, "success": 1, "visible": true, "name": "Counter-Strike 2", "appid": 730, "type": 0, "is_free": true,
            "assets": { "asset_url_format": "steam/apps/730/${FILENAME}?t=1", "library_capsule": "library_600x900.jpg", "library_hero": "library_hero.jpg", "header": "abc/header.jpg" } },
          { "item_type": 0, "id": 1675200, "success": 1, "visible": true, "name": "Steam Deck", "appid": 1675200, "type": 10,
            "assets": { "asset_url_format": "steam/apps/1675200/${FILENAME}", "library_capsule": "portrait.png" } },
          { "item_type": 0, "id": 1091500, "success": 1, "visible": true, "name": "Cyberpunk 2077", "appid": 1091500, "type": 0,
            "assets": { "asset_url_format": "steam/apps/1091500/${FILENAME}?t=2", "library_capsule": "6399de/library_capsule.jpg" } },
          { "item_type": 0, "id": 2000, "success": 1, "visible": true, "name": "A Soundtrack", "appid": 2000, "type": 11 },
          { "item_type": 0, "id": 228980, "success": 1, "visible": false },
          { "item_type": 0, "id": 3000, "success": 1, "visible": true, "name": "Bare Game", "appid": 3000, "type": 0 }
        ] } }
        """;

    [Fact]
    public void Store_items_keep_only_visible_games_with_their_real_artwork_paths()
    {
        var games = SteamStore.ParseStoreItems(StoreItems);

        Assert.Equal([730, 3000, 1091500], games.Keys.Order());
        Assert.Equal("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/1091500/6399de/library_capsule.jpg?t=2", games[1091500].CoverUrl);
        Assert.Equal("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/730/abc/header.jpg?t=1", games[730].HeaderUrl);

        // No assets: the plain paths
        Assert.Equal(SteamArt.Cover(3000), games[3000].CoverUrl);
        Assert.Equal("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/3000/logo.png", games[3000].LogoUrl);
    }

    [Fact]
    public void Charts_give_app_ids_in_rank_order()
    {
        var ids = SteamStore.ParseRanks("""
            { "response": { "rollup_date": 1, "ranks": [
              { "rank": 2, "appid": 570 }, { "rank": 1, "appid": 730 }, { "rank": 3, "appid": 1675200 }, { "rank": 4, "appid": 570 }
            ] } }
            """);

        Assert.Equal([730, 570, 1675200], ids);
    }

    [Fact]
    public void Top_releases_take_the_newest_pages()
    {
        var pages = SteamStore.ParseTopReleases("""
            { "response": { "pages": [
              { "name": "Top Releases of February 2025", "item_ids": [ { "appid": 2246340 }, { "appid": 1771300 } ] },
              { "name": "Empty", "item_ids": [] },
              { "name": "Top Releases of January 2025", "item_ids": [ { "appid": 2384580 } ] },
              { "name": "Top Releases of December 2024", "item_ids": [ { "appid": 1 } ] }
            ] } }
            """, 2);

        Assert.Equal(["Top Releases of February 2025", "Top Releases of January 2025"], pages.Select(p => p.Title));
        Assert.Equal([2246340, 1771300], pages[0].Ids);
    }

    [Fact]
    public void A_shelf_drops_hardware_and_anything_else_that_isnt_a_game()
    {
        var games = SteamStore.ParseStoreItems(StoreItems);

        var shelf = SteamStore.BuildShelf("most_played", "Most Played", [1675200, 730, 2000, 730, 999, 1091500], games);

        Assert.Equal([730, 1091500], shelf.Items.Select(i => i.AppId));
        Assert.Equal(SteamStore.ShelfSize, SteamStore.BuildShelf("k", "t", Enumerable.Range(1, 100), Enumerable.Range(1, 100).ToDictionary(i => i, i => new DiscoverItem(i, $"G{i}"))).Items.Count);
    }

    [Fact]
    public void Search_ids_are_read_in_order_for_the_type_check()
    {
        var ids = SteamStore.ParseSearchIds("""
            { "total": 3, "items": [
              { "type": "app", "name": "Steam Deck", "id": 1675200, "price": { "currency": "USD", "initial": 39900, "final": 39900 } },
              { "type": "sub", "name": "A package", "id": 5 },
              { "type": "app", "name": "Portal 2", "id": 620 }
            ] }
            """);

        // Steam Deck is still here: the store items answer is what drops it (type 10)
        Assert.Equal([1675200, 620], ids);
    }

    [Fact]
    public void Nothing_on_Discover_carries_a_price()
    {
        string[] priced = ["Price", "Discount", "DiscountPercent", "DiscountText", "HasDiscount", "IsFree"];

        foreach (var type in new[] { typeof(DiscoverItem), typeof(DiscoverAppDetails), typeof(DiscoverItemViewModel), typeof(DiscoverDetailViewModel) })
            Assert.DoesNotContain(type.GetProperties(), p => priced.Contains(p.Name));
    }

    [Fact]
    public void Broken_or_empty_responses_give_nothing()
    {
        Assert.Empty(SteamStore.ParseRanks("not json"));
        Assert.Empty(SteamStore.ParseRanks("{}"));
        Assert.Empty(SteamStore.ParseTopReleases("{\"response\":{}}", 2));
        Assert.Empty(SteamStore.ParseStoreItems("[]"));
        Assert.Empty(SteamStore.ParseSearchIds("{\"total\":0}"));
        Assert.Null(SteamStore.ParseAppDetails("""{ "10": { "success": false } }""", 10));
        Assert.Null(SteamStore.ParseAppDetails("""{ "10": { "success": true, "data": {} } }""", 11));
    }

    [Fact]
    public void App_details_give_text_screenshots_requirements_and_categories()
    {
        var details = SteamStore.ParseAppDetails("""
            { "620": { "success": true, "data": {
              "type": "game", "name": "Portal 2", "steam_appid": 620, "is_free": false,
              "short_description": "The &quot;Perpetual Testing Initiative&quot; continues.",
              "about_the_game": "<h1>About</h1><p>Line one<br>Line two</p><ul><li>First</li><li>Second</li></ul>",
              "screenshots": [ { "id": 0, "path_full": "https://cdn/ss0.jpg" }, { "id": 1, "path_full": "https://cdn/ss1.jpg" } ],
              "pc_requirements": { "minimum": "<strong>Minimum:</strong><br><ul><li>OS: Windows 7</li></ul>", "recommended": "" },
              "developers": [ "Valve" ], "publishers": [ "Valve" ],
              "genres": [ { "id": "1", "description": "Action" }, { "id": "25", "description": "Adventure" } ],
              "categories": [ { "id": 2, "description": "Single-player" }, { "id": 22, "description": "Steam Achievements" }, { "id": 23, "description": "Steam Cloud" } ],
              "release_date": { "coming_soon": false, "date": "18 Apr, 2011" },
              "price_overview": { "currency": "USD", "final_formatted": "$9.99" }
            } } }
            """, 620)!;

        Assert.Equal("The \"Perpetual Testing Initiative\" continues.", details.ShortDescription);
        Assert.Contains("Line one\nLine two", details.Description);
        Assert.Contains("• First", details.Description);
        Assert.Equal(["https://cdn/ss0.jpg", "https://cdn/ss1.jpg"], details.Screenshots);
        Assert.Contains("OS: Windows 7", details.MinimumRequirements);
        Assert.Null(details.RecommendedRequirements);
        Assert.Equal(["Action", "Adventure"], details.Genres);
        Assert.Equal([2, 22, 23], details.CategoryIds);
        Assert.Null(details.DrmNotice);

        var compatibility = details.Compatibility;
        Assert.True(compatibility.Achievements);
        Assert.True(compatibility.CloudSaves);
        Assert.False(compatibility.Multiplayer);
        Assert.False(compatibility.Controller);
        Assert.True(compatibility.IsReady);
    }

    [Fact]
    public void Third_party_drm_and_outside_accounts_need_a_check()
    {
        var details = SteamStore.ParseAppDetails("""
            { "9": { "success": true, "data": { "name": "Locked Game", "pc_requirements": [],
              "categories": [ { "id": 38 }, { "id": 18 } ],
              "drm_notice": "Denuvo Anti-tamper",
              "ext_user_account_notice": "EA account (Supports Linking to Steam Account)" } } }
            """, 9)!;

        var compatibility = details.Compatibility;

        Assert.False(compatibility.IsReady);
        Assert.True(compatibility.Multiplayer);
        Assert.True(compatibility.Controller);
        Assert.Equal(["Third-party DRM: Denuvo Anti-tamper", "Needs an outside account: EA account (Supports Linking to Steam Account)"], compatibility.Notices);
    }

    public static IEnumerable<object[]> MultiplayerCategories => [[1], [38], [48], [39]];

    [Theory]
    [MemberData(nameof(MultiplayerCategories))]
    public void Any_multiplayer_category_counts(int category)
        => Assert.True(OverlayCompatibility.From([category], null, "  ").Multiplayer && OverlayCompatibility.From([category], null, "  ").IsReady);

    [Theory]
    [InlineData("steam:620", 620)]
    [InlineData("STEAM:1", 1)]
    [InlineData("gog:620", null)]
    [InlineData("local:portal", null)]
    [InlineData("steam:abc", null)]
    [InlineData(null, null)]
    public void Library_steam_ids_are_read_from_canonical_ids(string? canonical, int? expected)
        => Assert.Equal(expected, DiscoverLibrary.SteamAppId(canonical));
}
