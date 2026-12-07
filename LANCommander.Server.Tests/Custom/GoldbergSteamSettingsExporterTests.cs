using System.IO.Compression;
using System.Text;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Data.Models;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class GoldbergSteamSettingsExporterTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    [Fact]
    public async Task BuildsAReadyToUseSteamSettingsFolder()
    {
        var achievements = new List<GameAchievement>
        {
            new() { Id = Guid.NewGuid(), ApiName = "ACH WIN/1", DisplayName = "Winner", Description = "Win", Hidden = false, IconFileId = Guid.NewGuid(), IconGrayFileId = Guid.NewGuid() },
            new() { Id = Guid.NewGuid(), ApiName = "ACH_SECRET", DisplayName = "Secret", Hidden = true },
        };

        var bytes = await GoldbergSteamSettingsExporter.BuildAsync("620", achievements,
            (a, gray) => Task.FromResult<byte[]?>(a.IconFileId == null ? null : gray ? Jpeg : Png));

        using var zip = new ZipArchive(new MemoryStream(bytes));

        zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ShouldBe(
        [
            "steam_settings/achievement_images/ACH_WIN_1.png",
            "steam_settings/achievement_images/ACH_WIN_1_gray.jpg",
            "steam_settings/achievements.json",
            "steam_settings/configs.user.ini",
            "steam_settings/steam_appid.txt",
        ]);

        Read(zip, "steam_settings/steam_appid.txt").ShouldBe("620");
        var ini = Read(zip, "steam_settings/configs.user.ini");
        ini.IndexOf("local_save_path=./saves", StringComparison.Ordinal).ShouldBeGreaterThan(ini.IndexOf("[user::saves]", StringComparison.Ordinal));
        ini.ShouldNotContain("\r");

        // The json reads back through the Goldberg importer, icons resolved inside steam_settings
        var result = new AchievementImportResult();
        var parsed = GoldbergAchievementImporter.Parse(Encoding.UTF8.GetBytes(Read(zip, "steam_settings/achievements.json")), result);

        parsed.Count.ShouldBe(2);
        parsed[0].ShouldBe(new GoldbergAchievementImporter.GoldbergAchievement(
            "ACH WIN/1", "Winner", "Win", false, "achievement_images/ACH_WIN_1.png", "achievement_images/ACH_WIN_1_gray.jpg"));
        parsed[1].Hidden.ShouldBeTrue();
        parsed[1].Icon.ShouldBeNull();
    }

    static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
