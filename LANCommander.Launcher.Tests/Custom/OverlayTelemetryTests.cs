using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>v2 telemetry from games (presence, stats, cloud files) and the overlay's commands to them.</summary>
public class OverlayTelemetryTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void PresenceUpdateIsReadFromDataOrTheTopLevel()
    {
        var nested = BridgePayloadMapper.MapTelemetry("""{"v":2,"type":"presence.update","data":{"key":"status","value":"In the Lobby"}}""", Now);
        var flat = BridgePayloadMapper.MapTelemetry("""{"type":"Presence.Update","key":"steam_display","value":"#Status_Playing"}""", Now);

        Assert.Equal(new PresenceUpdateTelemetry("status", "In the Lobby", Now), Assert.Single(nested));
        Assert.Equal(new PresenceUpdateTelemetry("steam_display", "#Status_Playing", Now), Assert.Single(flat));
    }

    [Fact]
    public void PresenceClearStatAndCloudFileAreRead()
    {
        var items = BridgePayloadMapper.MapTelemetry(
            """
            {"v":2,"type":"presence.clear"}
            {"v":2,"type":"stat.update","data":{"name":"kills","value":12}}
            {"v":2,"type":"stat.update","data":{"name":"accuracy","value":"0.75"}}
            {"v":2,"type":"cloud.file","data":{"op":"WRITE","path":"remote/save1.dat","bytes":2048}}
            """, Now);

        Assert.Collection(items,
            i => Assert.IsType<PresenceClearTelemetry>(i),
            i => Assert.Equal(new StatUpdateTelemetry("kills", 12, Now), i),
            i => Assert.Equal(new StatUpdateTelemetry("accuracy", 0.75, Now), i),
            i => Assert.Equal(new CloudFileTelemetry("write", "remote/save1.dat", 2048, Now), i));
    }

    [Theory]
    [InlineData("""{"type":"presence.update","data":{"value":"no key"}}""")]
    [InlineData("""{"type":"stat.update","data":{"name":"kills"}}""")]
    [InlineData("""{"type":"stat.update","data":{"name":"kills","value":"lots"}}""")]
    [InlineData("""{"type":"cloud.file","data":{"op":"write"}}""")]
    [InlineData("""{"type":"achievement.progress","data":{"apiName":"A","current":1,"max":2}}""")]
    [InlineData("not json")]
    public void IncompleteOrOtherMessagesGiveNothing(string payload)
        => Assert.Empty(BridgePayloadMapper.MapTelemetry(payload, Now));

    [Theory]
    [InlineData("presence.update")]
    [InlineData("presence.clear")]
    [InlineData("stat.update")]
    [InlineData("cloud.file")]
    public void TelemetryIsAControlMessageTheMapperPassesQuietly(string type)
    {
        var payload = "{\"v\":2,\"type\":\"" + type + "\",\"data\":{\"key\":\"status\",\"value\":\"x\",\"name\":\"n\",\"path\":\"p\"}}";
        var notes = new List<string>();

        Assert.Equal(type, BridgeMessages.GetControlType(payload));
        Assert.Empty(BridgePayloadMapper.MapAchievementUnlocks(payload, new Dictionary<string, string>(), trace: notes.Add));
        Assert.DoesNotContain(notes, n => n.Contains("ignored") || n.Contains("skipped"));
    }

    [Fact]
    public void AchievementUnlockFromAGameIsStillAnUnlock()
        => Assert.Null(BridgeMessages.GetControlType("""{"type":"achievement.unlock","apiName":"ACH_WIN"}"""));

    [Fact]
    public async Task StartedBridgesHandTelemetryToTheControlHandlerNotTheMapper()
    {
        var bridge = new CapturingBridge();
        var controls = new List<string>();
        var unlockCalls = 0;
        var gameId = Guid.NewGuid();

        await BridgeRuntime.StartBridgeAsync(bridge, new JsonObject(), new BridgeProfileDocument { GameId = gameId },
            new BridgePlaceholders(gameId, null, null), gameId, null, null,
            (_, _) => { unlockCalls++; return Task.CompletedTask; },
            NullLogger.Instance, CancellationToken.None,
            onControlMessage: (type, _) => { controls.Add(type); return ValueTask.CompletedTask; });

        await bridge.Context!.OnPayload(new BridgePayload("""{"v":2,"type":"stat.update","data":{"name":"kills","value":3}}"""));
        await bridge.Context.OnPayload(new BridgePayload("""{"v":2,"type":"presence.update","data":{"key":"status","value":"Boss fight"}}"""));

        Assert.Equal(["stat.update", "presence.update"], controls);
        Assert.Equal(0, unlockCalls);
    }

    [Fact]
    public async Task RuntimeAppliesTelemetryToTheLiveSession()
    {
        var live = new LiveSessionStore();
        var runtime = Runtime(live);
        var gameId = Guid.NewGuid();
        live.Begin(gameId);

        await runtime.HandleControlMessageForTest(gameId, "presence.update", new BridgePayload("""{"v":2,"type":"presence.update","data":{"key":"status","value":"Chapter 2"}}"""));
        await runtime.HandleControlMessageForTest(gameId, "stat.update", new BridgePayload("""{"v":2,"type":"stat.update","data":{"name":"deaths","value":4}}"""));

        var snapshot = live.Get(gameId)!;
        Assert.Equal("Chapter 2", snapshot.StatusText);
        Assert.Equal(4, Assert.Single(snapshot.Stats).Current);
    }

    [Fact]
    public void LiveSessionKeepsPresenceStatsAndSaveActivity()
    {
        var clock = Now;
        var live = new LiveSessionStore(() => clock);
        var gameId = Guid.NewGuid();
        var changes = 0;
        live.Changed += id => changes += id == gameId ? 1 : 0;

        live.Begin(gameId);
        live.Apply(gameId, [new PresenceUpdateTelemetry("steam_display", "#Menu", Now), new PresenceUpdateTelemetry("score", "10", Now)]);
        Assert.Equal("#Menu", live.Get(gameId)!.StatusText);

        live.Apply(gameId, [new PresenceUpdateTelemetry("status", "Main menu", Now)]);
        Assert.Equal("Main menu", live.Get(gameId)!.StatusText); // status wins over steam_display

        live.Apply(gameId, [new PresenceUpdateTelemetry("status", "", Now)]);
        Assert.Equal("#Menu", live.Get(gameId)!.StatusText); // empty value removes the key

        live.Apply(gameId, [new StatUpdateTelemetry("kills", 10, Now), new StatUpdateTelemetry("kills", 17, Now.AddSeconds(5))]);
        var kills = Assert.Single(live.Get(gameId)!.Stats);
        Assert.Equal((10d, 17d, 7d), (kills.Start, kills.Current, kills.Delta));

        live.Apply(gameId, [new CloudFileTelemetry("write", "a.sav", 100, Now), new CloudFileTelemetry("delete", "b.sav", null, Now), new CloudFileTelemetry("write", "c.sav", 50, Now)]);
        var snapshot = live.Get(gameId)!;
        Assert.Equal(2, snapshot.CloudWrites);
        Assert.Equal(150, snapshot.CloudBytesWritten);
        Assert.Equal("c.sav", snapshot.LastCloudFile!.Path);

        live.Apply(gameId, [new PresenceClearTelemetry(Now)]);
        Assert.Empty(live.Get(gameId)!.Presence);
        Assert.Null(live.Get(gameId)!.StatusText);

        clock = Now.AddMinutes(3);
        Assert.Equal(TimeSpan.FromMinutes(3), live.Get(gameId)!.Elapsed(clock));

        live.End(gameId);
        Assert.Null(live.Get(gameId));
        Assert.Equal(8, changes);
    }

    [Fact]
    public void CloudFileHistoryIsCapped()
    {
        var live = new LiveSessionStore();
        var gameId = Guid.NewGuid();

        live.Apply(gameId, Enumerable.Range(0, LiveSessionStore.CloudFileHistory + 5).Select(i => (BridgeTelemetry)new CloudFileTelemetry("write", $"{i}.sav", 1, Now)));

        var snapshot = live.Get(gameId)!;
        Assert.Equal(LiveSessionStore.CloudFileHistory, snapshot.RecentCloudFiles.Count);
        Assert.Equal(LiveSessionStore.CloudFileHistory + 5, snapshot.CloudWrites);
        Assert.Equal("5.sav", snapshot.RecentCloudFiles[0].Path);
    }

    [Fact]
    public void OutboundCommandsSerialiseAsV2Messages()
    {
        Assert.Equal("""{"v":2,"type":"overlay.state","active":true}""", BridgeMessages.CreateOverlayState(true));
        Assert.Equal("""{"v":2,"type":"overlay.state","active":false}""", BridgeMessages.CreateOverlayState(false));
        Assert.Equal("""{"v":2,"type":"controller.primary","index":2,"isolate":true}""", BridgeMessages.CreateControllerPrimary(2, true));
        Assert.Equal("""{"v":2,"type":"screenshot.trigger"}""", BridgeMessages.CreateScreenshotTrigger());
    }

    [Fact]
    public async Task RuntimeSendsCommandsToEveryDuplexSession()
    {
        var runtime = Runtime(null);
        var gameId = Guid.NewGuid();
        var pipe = new FakeDuplexSession(clients: 1);
        var socket = new FakeDuplexSession(clients: 2);

        runtime.AddSessionForTest(gameId, "transport.named-pipe", pipe);
        runtime.AddSessionForTest(gameId, "transport.unix-socket", socket);
        runtime.AddSessionForTest(gameId, "transport.file-watch", new FakeSession());

        Assert.Equal(3, await runtime.SendOverlayStateAsync(gameId, true));
        Assert.Equal(3, await runtime.SendPrimaryControllerAsync(gameId, 1, false));
        Assert.Equal(3, await runtime.SendTriggerScreenshotAsync(gameId));
        Assert.Equal(3, runtime.GetConnectedClients(gameId));

        Assert.Equal(
            ["""{"v":2,"type":"overlay.state","active":true}""", """{"v":2,"type":"controller.primary","index":1,"isolate":false}""", """{"v":2,"type":"screenshot.trigger"}"""],
            pipe.Sent);
        Assert.Equal(pipe.Sent, socket.Sent);

        // Not running: nothing to send to
        Assert.Equal(0, await runtime.SendOverlayStateAsync(Guid.NewGuid(), false));
    }

    private static BridgeRuntime Runtime(LiveSessionStore? live)
        => new(new ServiceCollection().BuildServiceProvider(), null!, null!, NullLogger<BridgeRuntime>.Instance, live: live);

    private sealed class CapturingBridge : IGameBridge
    {
        public GameBridgeContext? Context { get; private set; }

        public string Key => "test.capture";

        public string Description => "";

        public JsonObject SettingsSchema { get; } = new();

        public Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.FromResult<IGameBridgeSession>(new FakeSession());
        }
    }

    private class FakeSession : IGameBridgeSession
    {
        public string Endpoint => "fake";

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeDuplexSession(int clients) : FakeSession, IDuplexGameBridgeSession
    {
        public List<string> Sent { get; } = new();

        public int ConnectedClients => clients;

        public ValueTask<int> SendAsync(string message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return ValueTask.FromResult(clients);
        }
    }
}
