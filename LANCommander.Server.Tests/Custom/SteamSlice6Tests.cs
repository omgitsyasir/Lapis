using System.Text;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Settings;
using LANCommander.Server.Custom.Steam;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

/// <summary>v0.1.1: icon CDN failover, BOM-tolerant achievements.json, icon upload matching, Steam store parsing.</summary>
public class SteamSlice6Tests
{
    const string Json = """[{ "name": "ACH_WIN", "displayName": "Win", "icon": "images/abc123.jpg" }]""";

    [Fact]
    public void Utf8BomIsStrippedBeforeParsing()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Json)).ToArray();

        var parsed = GoldbergAchievementImporter.Parse(bytes, new AchievementImportResult());

        parsed.Single().Name.ShouldBe("ACH_WIN");
    }

    [Fact]
    public void Utf16WithBomIsDecoded()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Json)).ToArray();

        GoldbergAchievementImporter.Parse(bytes, new AchievementImportResult()).Single().Icon.ShouldBe("images/abc123.jpg");
    }

    [Fact]
    public void IconCandidatesTryEachCdnThenTheSchemaUrl()
    {
        var schemaUrl = "https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/440/0a1b2c.jpg";

        var candidates = SteamAchievementImporter.GetIconCandidates(schemaUrl, LapisSettingsService.DefaultSteamIconCdnBaseUrls)
            .Select(u => u.ToString()).ToList();

        candidates.ShouldBe([
            "https://shared.fastly.steamstatic.com/community_assets/images/apps/440/0a1b2c.jpg",
            "https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/440/0a1b2c.jpg",
        ]);
    }

    [Fact]
    public void IconCandidatesFallBackToTheSchemaUrlWhenHostsDiffer()
    {
        var schemaUrl = "https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/440/0a1b2c.jpg";

        var candidates = SteamAchievementImporter.GetIconCandidates(schemaUrl, ["https://cdn.example.com/apps"]);

        candidates.Select(u => u.ToString()).ShouldBe(["https://cdn.example.com/apps/440/0a1b2c.jpg", schemaUrl]);
    }

    [Fact]
    public void UrlListKeepsHttpsOnlyAndTrimsSlashes() =>
        LapisSettingsService.ParseUrlList("https://a.example/x/\r\n\r\n# note\nhttp://b.example\nnot a url\nhttps://a.example/x")
            .ShouldBe(["https://a.example/x"]);

    [Theory]
    [InlineData("https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/440/abc.jpg", "abc")]
    [InlineData("images/def.png", "def")]
    [InlineData(@"achievement_images\ghi.jpg", "ghi")]
    [InlineData(null, null)]
    public void IconStem(string? reference, string? stem) => AchievementIconUploader.StemOf(reference).ShouldBe(stem);

    [Theory]
    [InlineData("620", "620")]
    [InlineData(" https://store.steampowered.com/app/620/Portal_2/ ", "620")]
    [InlineData("Portal 2", null)]
    public void AppIdParsing(string input, string? appId) => SteamStoreClient.ParseAppId(input).ShouldBe(appId);

    [Fact]
    public void TrailerPrefersMp4MaxThenFallsBackToHls()
    {
        var legacy = new SteamStoreImporter.AppMovie
        {
            Id = 1, Name = "Launch",
            Mp4 = new() { ["480"] = "https://video.akamai.steamstatic.com/a/movie480.mp4", ["max"] = "https://video.akamai.steamstatic.com/a/movie_max.mp4" },
            Webm = new() { ["max"] = "https://video.akamai.steamstatic.com/a/movie_max.webm" },
        };
        var adaptive = new SteamStoreImporter.AppMovie { Id = 2, HlsH264 = "https://video.fastly.steamstatic.com/b/hls_264_master.m3u8" };

        SteamStoreClient.GetTrailerVariants(legacy).Select(v => v.Url).ShouldBe([
            "https://video.akamai.steamstatic.com/a/movie_max.mp4",
            "https://video.akamai.steamstatic.com/a/movie480.mp4",
        ]);
        SteamStoreClient.GetTrailerVariants(adaptive).Single().MimeType.ShouldBe("application/vnd.apple.mpegurl");
    }

    [Theory]
    [InlineData("https://video.akamai.steamstatic.com/x.mp4", true)]
    [InlineData("https://steamcdn-a.akamaihd.net/x.mp4", true)]
    [InlineData("https://evil.example/steamstatic.com/x.mp4", false)]
    [InlineData("http://video.akamai.steamstatic.com/x.mp4", false)]
    public void OnlySteamHostsAreRedirectedTo(string url, bool allowed) => SteamStoreClient.IsSteamHost(url).ShouldBe(allowed);
}

public class LapisReleaseTagTests
{
    [Theory]
    [InlineData("lapis-v0.1.1", "0.1.1")]
    [InlineData("v0.1.0", "0.1.0")]
    [InlineData("lapis-v1.0.0-rc.1", "1.0.0-rc.1")]
    [InlineData("nightly", null)]
    public void ParsesLapisReleaseTags(string tag, string? version) =>
        (LANCommander.Server.Custom.Updates.LapisGitHubService.ParseTag(tag)?.ToString()).ShouldBe(version);

    [Fact]
    public void ReleaseTagIsPrefixed() =>
        LANCommander.Server.Custom.Updates.LapisGitHubService.ReleaseTag("0.1.1").ShouldBe("lapis-v0.1.1");
}
