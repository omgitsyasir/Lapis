using System.Linq;
using Lapis.Launcher.Custom.Discover;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>Discover: parsing Steam's featured shelves, search and app details, and store HTML as text.</summary>
public class DiscoverTests
{
    private const string Featured = """
        {
          "top_sellers": { "id": "cat_topsellers", "name": "Top Sellers", "items": [
            { "id": 730, "type": 0, "name": "Counter-Strike 2", "discounted": false, "discount_percent": 0, "final_price": 0, "currency": "USD", "header_image": "https://cdn/730/header.jpg" },
            { "id": 1091500, "type": 0, "name": "Cyberpunk 2077", "discounted": true, "discount_percent": 50, "original_price": 5999, "final_price": 2999, "currency": "USD" },
            { "id": 99, "type": 1, "name": "A Bundle", "final_price": 100 },
            { "id": 730, "type": 0, "name": "Counter-Strike 2 again" }
          ] },
          "new_releases": { "items": [ { "id": "570", "type": 0, "name": "Dota 2", "final_price": 1999, "currency": "EUR" } ] },
          "specials": { "items": [] },
          "coming_soon": { "items": [ { "id": 1, "type": 0, "name": "Not shown" } ] },
          "status": 1
        }
        """;

    [Fact]
    public void Featured_shelves_come_in_order_with_games_only_once_each()
    {
        var shelves = SteamStore.ParseFeatured(Featured);

        Assert.Equal(["Top Sellers", "New Releases"], shelves.Select(s => s.Title));

        var top = shelves[0].Items;
        Assert.Equal([730, 1091500], top.Select(i => i.AppId));
        Assert.Equal("Free", top[0].Price);
        Assert.Equal("https://cdn/730/header.jpg", top[0].HeaderUrl);
        Assert.Equal("$29.99", top[1].Price);
        Assert.Equal(50, top[1].DiscountPercent);
        Assert.EndsWith("/1091500/header.jpg", top[1].HeaderUrl);
        Assert.Equal("https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/1091500/library_600x900.jpg", top[1].CoverUrl);

        Assert.Equal("19.99€", shelves[1].Items.Single().Price);
    }

    [Fact]
    public void Broken_or_empty_responses_give_nothing()
    {
        Assert.Empty(SteamStore.ParseFeatured("not json"));
        Assert.Empty(SteamStore.ParseFeatured("{}"));
        Assert.Empty(SteamStore.ParseSearch("{\"total\":0}"));
        Assert.Null(SteamStore.ParseAppDetails("""{ "10": { "success": false } }""", 10));
        Assert.Null(SteamStore.ParseAppDetails("""{ "10": { "success": true, "data": {} } }""", 11));
    }

    [Fact]
    public void Search_keeps_apps_and_works_out_the_discount()
    {
        var results = SteamStore.ParseSearch("""
            { "total": 3, "items": [
              { "type": "app", "name": "Portal 2", "id": 620, "tiny_image": "https://cdn/620/capsule.jpg", "price": { "currency": "USD", "initial": 999, "final": 199 } },
              { "type": "sub", "name": "A package", "id": 5 },
              { "type": "app", "name": "Free Thing", "id": 440 }
            ] }
            """);

        Assert.Equal([620, 440], results.Select(r => r.AppId));
        Assert.Equal("$1.99", results[0].Price);
        Assert.Equal(80, results[0].DiscountPercent);
        Assert.Null(results[1].Price);
    }

    [Fact]
    public void App_details_give_text_screenshots_and_requirements()
    {
        var details = SteamStore.ParseAppDetails("""
            { "620": { "success": true, "data": {
              "type": "game", "name": "Portal 2", "steam_appid": 620, "is_free": false,
              "short_description": "The &quot;Perpetual Testing Initiative&quot; continues.",
              "about_the_game": "<h1>About</h1><p>Line one<br>Line two</p><ul><li>First</li><li>Second</li></ul>",
              "header_image": "https://cdn/620/header.jpg",
              "screenshots": [ { "id": 0, "path_thumbnail": "t0", "path_full": "https://cdn/ss0.jpg" }, { "id": 1, "path_full": "https://cdn/ss1.jpg" } ],
              "pc_requirements": { "minimum": "<strong>Minimum:</strong><br><ul><li>OS: Windows 7</li></ul>", "recommended": "" },
              "developers": [ "Valve" ], "publishers": [ "Valve" ],
              "genres": [ { "id": "1", "description": "Action" }, { "id": "25", "description": "Adventure" } ],
              "release_date": { "coming_soon": false, "date": "18 Apr, 2011" },
              "price_overview": { "currency": "USD", "final_formatted": "$9.99" }
            } } }
            """, 620)!;

        Assert.Equal("Portal 2", details.Name);
        Assert.Equal("The \"Perpetual Testing Initiative\" continues.", details.ShortDescription);
        Assert.Contains("Line one\nLine two", details.Description);
        Assert.Contains("• First", details.Description);
        Assert.DoesNotContain("<", details.Description);
        Assert.Equal(["https://cdn/ss0.jpg", "https://cdn/ss1.jpg"], details.Screenshots);
        Assert.Contains("OS: Windows 7", details.MinimumRequirements);
        Assert.Null(details.RecommendedRequirements);
        Assert.Equal(["Action", "Adventure"], details.Genres);
        Assert.Equal("18 Apr, 2011", details.ReleaseDate);
        Assert.Equal("$9.99", details.Price);
    }

    [Fact]
    public void Requirements_given_as_an_empty_list_and_free_games_are_handled()
    {
        var details = SteamStore.ParseAppDetails("""
            { "1": { "success": true, "data": { "name": "Free Game", "is_free": true, "pc_requirements": [],
              "release_date": { "coming_soon": true, "date": "Q3 2027" } } } }
            """, 1)!;

        Assert.Null(details.MinimumRequirements);
        Assert.Equal("Free", details.Price);
        Assert.Equal("Coming soon (Q3 2027)", details.ReleaseDate);
        Assert.Empty(details.Screenshots);
    }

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
