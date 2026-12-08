using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Developer;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>
/// The emulator formats a file watch reads with no field mappings: NDJSON event streams (gbe_fork),
/// Goldberg / gbe_fork <c>achievements.json</c>, and CODEX / RUNE / SmartSteamEmu <c>achievements.ini</c>.
/// </summary>
public class BuiltInAchievementFormatTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<string, string> NoMappings = new();

    private const string GoldbergJson = """
        {
          "ACH_ONE": { "earned": true, "earned_time": 1794509420 },
          "ACH_TWO": { "earned": false, "earned_time": 0 },
          "ACH_THREE": { "earned": true, "earned_time": 0 }
        }
        """;

    private const string CodexIni = """
        [SteamAchievements]
        00000=ACH_ONE
        00001=ACH_TWO
        Count=2

        [ACH_ONE]
        Achieved=1
        CurProgress=0
        MaxProgress=0
        UnlockTime=1794509420

        [ACH_TWO]
        Achieved=0
        UnlockTime=0

        [ACH_RUNE]
        Unlocked = 1
        Time = 1700000000
        """;

    [Fact]
    public void NdjsonLinesEachMapToAnUnlock()
    {
        const string stream = """
            {"apiName":"ACH_ONE","unlockedAt":1794509420}
            {"apiName":"ACH_TWO","unlockedAt":"2026-01-02T03:04:05Z"}
            {"event":"heartbeat"}
            """;

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(stream, NoMappings, Now);

        Assert.Collection(unlocks,
            u => Assert.Equal(("ACH_ONE", DateTime.UnixEpoch.AddSeconds(1794509420)), (u.ApiName, u.UnlockedAt)),
            u => Assert.Equal(("ACH_TWO", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), (u.ApiName, u.UnlockedAt)));
    }

    [Fact]
    public void NdjsonSkipsABrokenLineAndSaysWhy()
    {
        var reasons = new List<string>();

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks("""
            {"apiName":"ACH_ONE"}
            {"apiName":"ACH_TWO",}}
            {"apiName":"ACH_THREE"}
            """, NoMappings, Now, reasons.Add);

        Assert.Equal(["ACH_ONE", "ACH_THREE"], unlocks.Select(u => u.ApiName));
        Assert.Contains(reasons, r => r.StartsWith("Line 2 skipped: parse error"));
    }

    [Fact]
    public void GoldbergAchievementsJsonNeedsNoMappings()
    {
        var reasons = new List<string>();

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(GoldbergJson, NoMappings, Now, reasons.Add);

        Assert.Collection(unlocks,
            u => Assert.Equal(("ACH_ONE", DateTime.UnixEpoch.AddSeconds(1794509420)), (u.ApiName, u.UnlockedAt)),
            u => Assert.Equal(("ACH_THREE", Now), (u.ApiName, u.UnlockedAt)));
        Assert.Contains("ACH_TWO skipped: not earned", reasons);
        Assert.Equal("Goldberg achievements.json", BridgePayloadMapper.DescribeFormat(GoldbergJson, NoMappings));
    }

    [Fact]
    public void CodexIniReadsAchievedAndUnlockedSections()
    {
        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(CodexIni, NoMappings, Now);

        Assert.Collection(unlocks,
            u => Assert.Equal(("ACH_ONE", DateTime.UnixEpoch.AddSeconds(1794509420)), (u.ApiName, u.UnlockedAt)),
            u => Assert.Equal(("ACH_RUNE", DateTime.UnixEpoch.AddSeconds(1700000000)), (u.ApiName, u.UnlockedAt)));
    }

    [Fact]
    public void IniWithABomAndCrLfStillReads()
    {
        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks("﻿[ACH_WIN]\r\nAchieved=1\r\nUnlockTime=1700000000\r\n", NoMappings, Now));

        Assert.Equal("ACH_WIN", unlock.ApiName);
    }

    [Fact]
    public void SingleEventsStillWorkAndMissingApiNameIsExplained()
    {
        var reasons = new List<string>();

        Assert.Single(BridgePayloadMapper.MapAchievementUnlocks("""{"apiName":"ACH_WIN"}""", NoMappings, Now));
        Assert.Empty(BridgePayloadMapper.MapAchievementUnlocks("""{"event":"heartbeat"}""", NoMappings, Now, reasons.Add));
        Assert.Contains(reasons, r => r.Contains("missing apiName"));
    }

    [Fact]
    public void CustomMappingsStillWinOverDetection()
    {
        var mappings = new Dictionary<string, string> { ["achievement.apiName"] = "$.id" };

        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks("""{"id":"BOSS","apiName":"IGNORED"}""", mappings, Now));

        Assert.Equal("BOSS", unlock.ApiName);
    }

    [Fact]
    public void PathAlternativesTakeTheFirstWithAValue()
    {
        var mappings = new Dictionary<string, string>
        {
            ["achievement.apiName"] = "$.id|$.name",
            ["achievement.unlockedAt"] = "$.at|$.time",
        };

        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks("""{"name":"ACH","time":1700000000}""", mappings, Now));

        Assert.Equal(("ACH", DateTime.UnixEpoch.AddSeconds(1700000000)), (unlock.ApiName, unlock.UnlockedAt));
    }

    [Theory]
    [InlineData("achievements.json")]
    [InlineData("achievements.ini")]
    public async Task FileWatchWithoutMappingsReportsEarnedAchievements(string fileName)
    {
        var folder = Path.Combine(Path.GetTempPath(), "lapis-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), fileName.EndsWith(".json") ? GoldbergJson : CodexIni);

            var profile = new BridgeProfileDocument { Transport = BridgeTransportMode.FileWatch, EndpointName = "{installDir}/" + fileName };
            var received = new TaskCompletionSource<IReadOnlyList<BridgeAchievementUnlock>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gameId = Guid.NewGuid();

            await using var session = await BridgeRuntime.StartBridgeAsync(
                new FileWatchBridge(NullLogger<FileWatchBridge>.Instance), new JsonObject(), profile,
                new BridgePlaceholders(gameId, null, folder), gameId, null, folder,
                (unlocks, payload) =>
                {
                    Assert.True(payload.IsInitialState);
                    received.TrySetResult(unlocks);
                    return Task.CompletedTask;
                },
                NullLogger.Instance, CancellationToken.None);

            var unlocks = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Contains(unlocks, u => u.ApiName == "ACH_ONE");
            Assert.DoesNotContain(unlocks, u => u.ApiName == "ACH_TWO");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void DevLogFilesTaggedAndCategorisedLines()
    {
        var log = new LapisDevLog();
        using var provider = new DevLogProvider(log);

        provider.CreateLogger("LANCommander.Launcher.Custom.Developer.LapisDevTrace").LogInformation("[{Category}] {Message}", DevLogCategory.Launch, "env set");
        provider.CreateLogger("LANCommander.Launcher.Custom.Bridges.BridgeRuntime").LogDebug("watching");
        provider.CreateLogger("LANCommander.SDK.Clients.GameClient").LogDebug("too chatty");
        provider.CreateLogger("Some.Other.Category").LogWarning("[Bridge] not ours");

        Assert.Collection(log.Snapshot(),
            e => Assert.Equal((DevLogCategory.Launch, "env set"), (e.Category, e.Message)),
            e => Assert.Equal((DevLogCategory.Bridge, "watching"), (e.Category, e.Message)));
    }
}
