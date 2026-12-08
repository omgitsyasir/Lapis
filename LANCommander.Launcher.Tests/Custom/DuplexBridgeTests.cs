using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Identity;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>Pipes and sockets talk both ways, control messages stay out of the mapper, and the player identity reaches games.</summary>
public class DuplexBridgeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task NamedPipeGreetsAClientAndRepliesOnItsConnection()
    {
        var received = new TaskCompletionSource<BridgePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = Context($"lapis-test-{Guid.NewGuid():N}",
            onConnected: c => c.SendAsync(BridgeMessages.CreateStateSync(["ACH_A", "ACH_B"])),
            onPayload: async p =>
            {
                await p.Connection!.SendAsync(BridgeMessages.CreatePong());
                received.TrySetResult(p);
            });

        await using var session = await new NamedPipeBridge(NullLogger<NamedPipeBridge>.Instance).StartAsync(context, CancellationToken.None);
        await using var client = new NamedPipeClientStream(".", session.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);

        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

        var sync = JsonNode.Parse((await reader.ReadLineAsync().WaitAsync(Wait))!)!;
        Assert.Equal(2, sync["v"]!.GetValue<int>());
        Assert.Equal("state.sync", sync["type"]!.GetValue<string>());
        Assert.Equal(["ACH_A", "ACH_B"], sync["unlocked"]!.AsArray().Select(n => n!.GetValue<string>()));

        await client.WriteAsync(Encoding.UTF8.GetBytes("{\"v\":2,\"type\":\"ping\"}\n"));
        await client.FlushAsync();

        Assert.Equal("{\"v\":2,\"type\":\"ping\"}", (await received.Task.WaitAsync(Wait)).Text);
        Assert.Equal("{\"v\":2,\"type\":\"pong\"}", await reader.ReadLineAsync().WaitAsync(Wait));

        // The session writes to every connected client
        var duplex = Assert.IsAssignableFrom<IDuplexGameBridgeSession>(session);
        Assert.Equal(1, duplex.ConnectedClients);
        Assert.Equal(1, await duplex.SendAsync(BridgeMessages.CreateAchievementUnlock("ACH_C")));

        var unlock = JsonNode.Parse((await reader.ReadLineAsync().WaitAsync(Wait))!)!;
        Assert.Equal("achievement.unlock", unlock["type"]!.GetValue<string>());
        Assert.Equal("ACH_C", unlock["apiName"]!.GetValue<string>());
    }

    [Fact]
    public async Task UnixSocketGreetsAClient()
    {
        var context = Context($"lapis-test-{Guid.NewGuid():N}",
            onConnected: c => c.SendAsync(BridgeMessages.CreateStateSync([])),
            onPayload: _ => ValueTask.CompletedTask);

        await using var session = await new UnixSocketBridge(NullLogger<UnixSocketBridge>.Instance).StartAsync(context, CancellationToken.None);

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(session.Endpoint));

        await using var stream = new NetworkStream(socket);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        Assert.Equal("{\"v\":2,\"type\":\"state.sync\",\"unlocked\":[],\"progress\":{}}", await reader.ReadLineAsync().WaitAsync(Wait));
    }

    [Theory]
    [InlineData("{\"v\":2,\"type\":\"pong\"}", "pong")]
    [InlineData("{\"v\":2,\"type\":\"session.start\",\"pid\":12}", "session.start")]
    [InlineData(" {\"type\":\"Session.End\"} ", "session.end")]
    [InlineData("{\"v\":2,\"type\":\"achievement.unlock\",\"apiName\":\"A\"}", null)]
    [InlineData("{\"apiName\":\"A\"}", null)]
    [InlineData("[ACH_A]\nAchieved=1", null)]
    public void ControlMessagesAreRecognised(string text, string? expected)
        => Assert.Equal(expected, BridgeMessages.GetControlType(text));

    [Fact]
    public void TheMapperPassesOverControlMessagesQuietly()
    {
        var notes = new List<string>();
        var stream = "{\"v\":2,\"type\":\"session.start\"}\n{\"v\":2,\"type\":\"achievement.unlock\",\"apiName\":\"ACH_A\"}\n{\"v\":2,\"type\":\"pong\"}\n{\"v\":2,\"type\":\"session.end\"}";

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(stream, new Dictionary<string, string>(), trace: notes.Add);

        Assert.Equal("ACH_A", Assert.Single(unlocks).ApiName);
        Assert.DoesNotContain(notes, n => n.Contains("missing apiName"));

        Assert.Empty(BridgePayloadMapper.MapAchievementUnlocks("{\"v\":2,\"type\":\"pong\"}", new Dictionary<string, string>(), trace: notes.Add));
        Assert.DoesNotContain(notes, n => n.Contains("skipped"));
    }

    [Theory]
    [InlineData("76561197960287930", true)]
    [InlineData("76561198000000000", true)]
    [InlineData("7656119796028793", false)]
    [InlineData("765611979602879301", false)]
    [InlineData("7656119796028793a", false)]
    [InlineData("99999999999999999", true)]
    [InlineData("", false)]
    public void SteamIdsAreSeventeenDigits(string steamId, bool valid)
        => Assert.Equal(valid, LapisPlayerIdentity.ValidateSteamId(steamId) == null);

    [Fact]
    public async Task IdentityDefaultsAndSaves()
    {
        using var temp = new TempStore();
        var identity = new LapisPlayerIdentity(new ServiceCollection().BuildServiceProvider(), temp.Store);

        Assert.Equal(LapisPlayerIdentity.DefaultSteamId, identity.GetSteamId());
        Assert.Equal(LapisPlayerIdentity.FallbackName, await identity.GetPersonaNameAsync());

        identity.Save("yasir", "76561198000000001");

        Assert.Equal("yasir", await identity.GetPersonaNameAsync());
        Assert.Equal("76561198000000001", identity.GetSteamId());
        Assert.Throws<ArgumentException>(() => identity.Save("yasir", "123"));

        // The default is stored as "follow the default"
        identity.Save("", LapisPlayerIdentity.DefaultSteamId);
        Assert.Equal(("", ""), identity.GetSaved());
    }

    [Fact]
    public async Task ProcessStarterAddsThePlayerIdentity()
    {
        using var temp = new TempStore();
        var identity = new LapisPlayerIdentity(new ServiceCollection().BuildServiceProvider(), temp.Store);
        identity.Save("yasir", "");

        var startInfo = new ProcessStartInfo(OperatingSystem.IsWindows() ? "game.exe" : "/games/x/game");
        var starter = new BridgeEnvironmentProcessStarter(null,
            BridgeRuntimeTestAccess.WithEnvironment(Guid.Empty, new() { ["LAPIS_GAME_ID"] = "42", ["LAPIS_STEAM_ID"] = "from-profile" }),
            NullLogger<BridgeEnvironmentProcessStarter>.Instance, identity: identity);

        await starter.StartAsync(new GameProcessStartContext(startInfo, Guid.Empty, "", null!, null!), CancellationToken.None);

        Assert.Equal("42", startInfo.Environment["LAPIS_GAME_ID"]);
        Assert.Equal("yasir", startInfo.Environment["LAPIS_PLAYER_NAME"]);
        Assert.Equal(LapisPlayerIdentity.DefaultSteamId, startInfo.Environment["LAPIS_STEAM_ID"]);
        Assert.Equal("1", startInfo.Environment["LAPIS_SUPPRESS_EMULATOR_OVERLAY"]);
    }

    private static GameBridgeContext Context(string endpoint, Func<IGameBridgeConnection, ValueTask<bool>> onConnected, Func<BridgePayload, ValueTask> onPayload)
    {
        var gameId = Guid.NewGuid();

        return new GameBridgeContext
        {
            GameId = gameId,
            Profile = new BridgeProfileDocument { GameId = gameId },
            Settings = new JsonObject(),
            Endpoint = endpoint,
            ResolvePlaceholders = new BridgePlaceholders(gameId, null, null).Resolve,
            OnConnected = async c => await onConnected(c),
            OnPayload = onPayload,
        };
    }

    private sealed class TempStore : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lapis-test-{Guid.NewGuid():N}");

        public TempStore()
        {
            Directory.CreateDirectory(_directory);
            Store = new LapisStore(Path.Combine(_directory, "lapis.db"));
        }

        public LapisStore Store { get; }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
