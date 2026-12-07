using System.Text;
using LANCommander.Server.Custom.Achievements;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class GoldbergAchievementImporterTests
{
    [Fact]
    public void ParsesGoldbergAndGbeForkFormats()
    {
        const string json = """
            [
              { "name": "ACH_ONE", "displayName": "One", "description": "First", "hidden": "0", "icon": "images/one.jpg", "icon_gray": "images/one_gray.jpg" },
              { "name": "ACH_TWO", "displayName": { "english": "Two", "german": "Zwei" }, "description": { "german": "Zweite" }, "hidden": 1, "icongray": "https://cdn.example/two.jpg" },
              { "displayName": "No name" },
            ]
            """;

        var result = new AchievementImportResult { Source = GoldbergAchievementImporter.Source };
        var parsed = GoldbergAchievementImporter.Parse(Encoding.UTF8.GetBytes(json), result);

        parsed.Count.ShouldBe(2);
        parsed[0].ShouldBe(new GoldbergAchievementImporter.GoldbergAchievement("ACH_ONE", "One", "First", false, "images/one.jpg", "images/one_gray.jpg"));
        parsed[1].DisplayName.ShouldBe("Two");
        parsed[1].Description.ShouldBe("Zweite");
        parsed[1].Hidden.ShouldBeTrue();
        parsed[1].IconGray.ShouldBe("https://cdn.example/two.jpg");
        result.Warnings.ShouldHaveSingleItem();
    }

    [Fact]
    public void RejectsWhatIsNotAnArray() =>
        Should.Throw<AchievementImportException>(() =>
            GoldbergAchievementImporter.Parse("{}"u8.ToArray(), new AchievementImportResult()));
}
