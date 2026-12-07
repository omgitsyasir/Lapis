using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using LANCommander.Launcher.Custom.Bridges;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

public class BridgePayloadMapperTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DefaultMappingsReadOneUnlockPerMessage()
    {
        var unlocks = BridgePayloadMapper.MapAchievementUnlocks("""{"apiName":"ACH_WIN","unlockedAt":1700000000}""", new Dictionary<string, string>(), Now);

        var unlock = Assert.Single(unlocks);
        Assert.Equal("ACH_WIN", unlock.ApiName);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(1700000000), unlock.UnlockedAt);
    }

    [Fact]
    public void CustomPathsReachNestedFields()
    {
        var mappings = new Dictionary<string, string>
        {
            ["achievement.apiName"] = "$.ach.id",
            ["achievement.unlockedAt"] = "$['ach']['when']",
        };

        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks("""{"ach":{"id":"BOSS","when":"2026-01-02T03:04:05Z"}}""", mappings, Now));

        Assert.Equal("BOSS", unlock.ApiName);
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), unlock.UnlockedAt);
    }

    [Fact]
    public void GoldbergAchievementsFileMapsEarnedRecords()
    {
        const string file = """
            {
              "ACH_ONE": { "earned": true, "earned_time": 1700000000 },
              "ACH_TWO": { "earned": false, "earned_time": 0 },
              "ACH_THREE": { "earned": true, "earned_time": 0 }
            }
            """;

        var mappings = new Dictionary<string, string>
        {
            ["payload.records"] = "$.*",
            ["achievement.apiName"] = "@key",
            ["achievement.earned"] = "$.earned",
            ["achievement.unlockedAt"] = "$.earned_time",
        };

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(file, mappings, Now);

        Assert.Collection(unlocks,
            u => Assert.Equal(("ACH_ONE", DateTime.UnixEpoch.AddSeconds(1700000000)), (u.ApiName, u.UnlockedAt)),
            u => Assert.Equal(("ACH_THREE", Now), (u.ApiName, u.UnlockedAt)));
    }

    [Fact]
    public void IniSectionsAreRecords()
    {
        const string ini = """
            ; written by the game
            [ACH_A]
            Achieved=1
            UnlockTime=1700000000000

            [ACH_B]
            Achieved=0
            """;

        var mappings = new Dictionary<string, string>
        {
            ["payload.format"] = "ini",
            ["payload.records"] = "$.*",
            ["achievement.apiName"] = "@key",
            ["achievement.earned"] = "$.Achieved",
            ["achievement.unlockedAt"] = "$.UnlockTime",
        };

        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks(ini, mappings, Now));

        Assert.Equal("ACH_A", unlock.ApiName);
        Assert.Equal(DateTime.UnixEpoch.AddMilliseconds(1700000000000), unlock.UnlockedAt);
    }

    [Fact]
    public void ArraysOfRecordsWork()
    {
        var mappings = new Dictionary<string, string>
        {
            ["payload.records"] = "$.unlocked[*]",
            ["achievement.apiName"] = "$",
        };

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks("""{"unlocked":["A","B"]}""", mappings, Now);

        Assert.Equal(["A", "B"], unlocks.ConvertAll(u => u.ApiName));
    }

    [Fact]
    public void MessagesWithoutTheFieldAreIgnored() =>
        Assert.Empty(BridgePayloadMapper.MapAchievementUnlocks("""{"presence":"In menus"}""", new Dictionary<string, string>(), Now));

    [Fact]
    public void BrokenJsonIsAFormatException() =>
        Assert.Throws<FormatException>(() => BridgePayloadMapper.MapAchievementUnlocks("{nope", new Dictionary<string, string>(), Now));

    [Theory]
    [InlineData("$.a.b", new[] { "a", "b" })]
    [InlineData("$['a b'][0].*", new[] { "a b", "0", "*" })]
    [InlineData("a.b", new[] { "a", "b" })]
    [InlineData("$", new string[0])]
    public void PathsSplitIntoSegments(string path, string[] expected) =>
        Assert.Equal(expected, BridgePayloadMapper.Segments(path));

    [Fact]
    public void SettingsAreCheckedAgainstTheSchema()
    {
        var schema = JsonNode.Parse("""
            { "type": "object", "required": ["endpoint"],
              "properties": { "endpoint": { "type": "string" }, "retries": { "type": "integer" } } }
            """)!.AsObject();

        Assert.Empty(BridgeSettingsValidator.Validate(schema, JsonNode.Parse("""{"endpoint":"x","retries":3,"extra":true}""")!.AsObject()));
        Assert.Equal(2, BridgeSettingsValidator.Validate(schema, JsonNode.Parse("""{"retries":"three"}""")!.AsObject()).Count);
    }
}
