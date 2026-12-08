using System;
using System.Collections.Generic;
using System.IO;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Compatibility;
using LANCommander.SDK.Enums;
using Xunit;
using ManifestAction = LANCommander.SDK.Models.Manifest.Action;
using ManifestGame = LANCommander.SDK.Models.Manifest.Game;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>
/// What a game connects to on each OS, gbe_fork's events that must never read as unlocks, and the notice for
/// actions the launcher hides on this OS.
/// </summary>
public class BridgePlatformAndProtocolTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private static BridgeProfileDocument PipeProfile() => new()
    {
        Transport = BridgeTransportMode.NamedPipe,
        EndpointName = "lapis-bridge-{gameId}",
        EnvironmentVariables = { ["LAPIS_BRIDGE_ENDPOINT"] = "{endpoint}" },
    };

    // ---- Transport per OS ---------------------------------------------------------------------------------

    [Fact]
    public void WindowsKeepsTheNamedPipe()
    {
        var profile = PipeProfile();

        Assert.Same(profile, WineBridgeProfile.ForPlatform(profile, isWindows: true));
    }

    [Fact]
    public void ElsewhereANamedPipeBecomesTheUnixSocketGbeForkOpens()
    {
        var served = WineBridgeProfile.ForPlatform(PipeProfile(), isWindows: false);

        Assert.Equal(BridgeTransportMode.UnixSocket, served.Transport);
        Assert.Equal("lapis-bridge-{gameId}", served.EndpointName);
        Assert.Equal("{endpoint}", served.EnvironmentVariables["LAPIS_BRIDGE_ENDPOINT"]);
    }

    [Fact]
    public void ProfilesWithoutAPipeAreLeftAlone()
    {
        var profile = new BridgeProfileDocument { Transport = BridgeTransportMode.FileWatch, EndpointName = "{installDir}/achievements.json" };

        Assert.Same(profile, WineBridgeProfile.ForPlatform(profile, isWindows: false));
    }

    [Theory]
    [InlineData("lapis-bridge-1", "lapis-bridge-1.sock")]
    [InlineData("game.v2", "game.v2")]
    [InlineData("trailing.", "trailing.")]
    public void SocketNamesGetSockOnlyWithoutADotLikeGbeFork(string endpoint, string expectedName)
        => Assert.Equal(expectedName, Path.GetFileName(UnixSocketBridge.ResolvePath(endpoint)));

    // ---- gbe_fork events that aren't unlocks ----------------------------------------------------------------

    [Theory]
    [InlineData("achievement.cleared")]
    [InlineData("stats.reset")]
    [InlineData("screenshot.saved")]
    [InlineData("bridge.dropped")]
    public void GbeForkEventsAreControlMessages(string type)
        => Assert.Equal(type, BridgeMessages.GetControlType("{\"v\":2,\"type\":\"" + type + "\",\"data\":{}}"));

    [Fact]
    public void AClearedAchievementIsNeverAnUnlockEvenWhenMappingsReachIntoData()
    {
        var mappings = new Dictionary<string, string> { ["achievement.apiName"] = "$.apiName|$.data.apiName" };
        const string stream = """
            {"v":2,"type":"achievement.unlocked","ts":1,"appId":480,"pid":1,"apiName":"WIN","unlockedAt":1700000000,"data":{"apiName":"WIN","unlocked":true,"unlockedAt":1700000000}}
            {"v":2,"type":"achievement.cleared","ts":2,"appId":480,"pid":1,"data":{"apiName":"LOSE","unlocked":false}}
            """;

        var unlock = Assert.Single(BridgePayloadMapper.MapAchievementUnlocks(stream, mappings, Now));

        Assert.Equal("WIN", unlock.ApiName);
    }

    [Theory]
    [InlineData("bridge.dropped", """{"v":2,"type":"bridge.dropped","data":{"count":7}}""", 7)]
    [InlineData("session.end", """{"v":2,"type":"session.end","data":{"dropped":3}}""", 3)]
    [InlineData("session.end", """{"v":2,"type":"session.end","data":{"dropped":0}}""", 0)]
    [InlineData("session.end", """{"v":2,"type":"session.end"}""", 0)]
    [InlineData("ping", """{"v":2,"type":"ping","data":{"count":7}}""", 0)]
    [InlineData("bridge.dropped", "not json", 0)]
    public void ReadsHowManyEventsTheEmulatorLost(string type, string text, long expected)
        => Assert.Equal(expected, BridgeMessages.GetDroppedCount(type, text));

    // ---- Actions hidden on this OS ----------------------------------------------------------------------------

    private static RuntimePlatform ThisOs => OperatingSystem.IsWindows() ? RuntimePlatform.Windows
        : OperatingSystem.IsMacOS() ? RuntimePlatform.macOS
        : RuntimePlatform.Linux;

    private static RuntimePlatform OtherOs => OperatingSystem.IsWindows() ? RuntimePlatform.Linux : RuntimePlatform.Windows;

    private static ManifestGame GameWith(params (string Name, RuntimePlatform Platforms)[] actions)
    {
        var game = new ManifestGame();

        foreach (var (name, platforms) in actions)
            game.Actions.Add(new ManifestAction { Name = name, Type = ActionType.Primary, Platforms = platforms });

        return game;
    }

    [Fact]
    public void NoNoticeWhenEveryActionRunsHere()
        => Assert.Null(LapisCompatibility.HiddenActionsNotice(GameWith(("Play", ThisOs))));

    [Fact]
    public void NoticeNamesEveryActionWhenAllAreHidden()
    {
        var notice = LapisCompatibility.HiddenActionsNotice(GameWith(("Play", OtherOs)));

        Assert.NotNull(notice);
        Assert.Contains("every action", notice);
        Assert.Contains("'Play'", notice);
    }

    [Fact]
    public void NoticeNamesOnlyTheHiddenOnes()
    {
        var notice = LapisCompatibility.HiddenActionsNotice(GameWith(("Play", ThisOs), ("Editor", OtherOs)));

        Assert.NotNull(notice);
        Assert.Contains("'Editor'", notice);
        Assert.DoesNotContain("'Play'", notice);
    }

    [Fact]
    public void NoNoticeWithoutPlayableActions()
        => Assert.Null(LapisCompatibility.HiddenActionsNotice(new ManifestGame()));
}
