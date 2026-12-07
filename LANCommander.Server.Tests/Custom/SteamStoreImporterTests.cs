using System.Text;
using LANCommander.Server.Custom.Steam;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class SteamStoreImporterTests
{
    const string AppDetails = """
        {
          "620": {
            "success": true,
            "data": {
              "short_description": "The &quot;perpetual testing initiative&quot; continues.",
              "about_the_game": "<p>Long <b>about</b></p>",
              "release_date": { "coming_soon": false, "date": "18 Apr, 2011" },
              "developers": ["Valve", "valve"],
              "publishers": ["Valve"],
              "genres": [{ "id": "1", "description": "Action" }, { "id": "25", "description": "Adventure" }],
              "screenshots": [{ "id": 0, "path_thumbnail": "https://cdn.example/t.jpg", "path_full": "https://cdn.example/1.jpg?t=1" }]
            }
          }
        }
        """;

    [Fact]
    public void ReadsAppDetails()
    {
        var details = SteamStoreImporter.ParseAppDetails(Encoding.UTF8.GetBytes(AppDetails), "620").ShouldNotBeNull();

        SteamStoreImporter.Describe(details).ShouldBe("The \"perpetual testing initiative\" continues.");
        SteamStoreImporter.ParseReleaseDate(details.ReleaseDate?.Date).ShouldBe(new DateTime(2011, 4, 18, 0, 0, 0, DateTimeKind.Utc));
        details.Developers.ShouldBe(["Valve", "valve"]);
        details.Genres!.Select(g => g.Description).ShouldBe(["Action", "Adventure"]);
        details.Screenshots!.Single().PathFull.ShouldBe("https://cdn.example/1.jpg?t=1");
    }

    [Fact]
    public void UnsuccessfulOrMissingAppsHaveNoDetails()
    {
        SteamStoreImporter.ParseAppDetails("""{ "1": { "success": false } }"""u8.ToArray(), "1").ShouldBeNull();
        SteamStoreImporter.ParseAppDetails(Encoding.UTF8.GetBytes(AppDetails), "999").ShouldBeNull();
    }

    [Fact]
    public void FallsBackToAboutTheGameAsPlainText()
    {
        var details = new SteamStoreImporter.AppDetails { AboutTheGame = "<h2>Title</h2><p>One &amp; two<br>three</p>" };

        SteamStoreImporter.Describe(details).ShouldBe("Title\nOne & two\nthree");
    }

    [Theory]
    [InlineData("Aug 21, 2012", 2012, 8, 21)]
    [InlineData("21 Aug, 2012", 2012, 8, 21)]
    [InlineData("August 2012", 2012, 8, 1)]
    [InlineData("2012", 2012, 1, 1)]
    public void ParsesSteamReleaseDates(string value, int year, int month, int day) =>
        SteamStoreImporter.ParseReleaseDate(value).ShouldBe(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc));

    [Theory]
    [InlineData("Coming soon")]
    [InlineData("To be announced")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownReleaseDatesAreNull(string? value) =>
        SteamStoreImporter.ParseReleaseDate(value).ShouldBeNull();
}
