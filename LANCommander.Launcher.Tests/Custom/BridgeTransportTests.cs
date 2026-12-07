using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>Each transport receives what a game sends, and the profile's environment reaches the process.</summary>
public class BridgeTransportTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task NamedPipeReceivesLines()
    {
        var name = $"lapis-test-{Guid.NewGuid():N}";
        var (context, received) = Context(name);

        await using var session = await new NamedPipeBridge(NullLogger<NamedPipeBridge>.Instance).StartAsync(context, CancellationToken.None);

        await using (var client = new NamedPipeClientStream(".", session.Endpoint, PipeDirection.Out, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000);
            await client.WriteAsync(Encoding.UTF8.GetBytes("{\"apiName\":\"A\"}\n"));
        }

        Assert.Equal("{\"apiName\":\"A\"}", (await received.Task.WaitAsync(Wait)).Text);
    }

    [Fact]
    public async Task UnixSocketReceivesLines()
    {
        var (context, received) = Context($"lapis-test-{Guid.NewGuid():N}");

        await using var session = await new UnixSocketBridge(NullLogger<UnixSocketBridge>.Instance).StartAsync(context, CancellationToken.None);

        using (var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(session.Endpoint));
            await socket.SendAsync(Encoding.UTF8.GetBytes("hello\n"), System.Net.Sockets.SocketFlags.None);
        }

        Assert.Equal("hello", (await received.Task.WaitAsync(Wait)).Text);
    }

    [Fact]
    public async Task LocalHttpTakesPostBodiesOnAFreePort()
    {
        var (context, received) = Context("lapis-bridge-{gameId}");

        await using var session = await new LocalHttpBridge(NullLogger<LocalHttpBridge>.Instance).StartAsync(context, CancellationToken.None);

        Assert.StartsWith("http://127.0.0.1:", session.Endpoint);

        using var http = new HttpClient();
        using var response = await http.PostAsync(session.Endpoint, new StringContent("[ACH]\nAchieved=1"));

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("[ACH]\nAchieved=1", (await received.Task.WaitAsync(Wait)).Text);
        Assert.True((await http.GetAsync(session.Endpoint)).IsSuccessStatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(session.Endpoint + "elsewhere")).StatusCode);
    }

    [Fact]
    public async Task FileWatchReadsExistingFilesAsInitialStateThenChanges()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"lapis-test-{Guid.NewGuid():N}");
        var file = Path.Combine(folder, "480", "achievements.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "first");

        try
        {
            var payloads = new List<BridgePayload>();
            var changed = new TaskCompletionSource<BridgePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = Context(Path.Combine(folder, "*", "achievements.json"), payload =>
            {
                lock (payloads)
                    payloads.Add(payload);

                if (!payload.IsInitialState)
                    changed.TrySetResult(payload);
            });

            await using var session = await new FileWatchBridge(NullLogger<FileWatchBridge>.Instance).StartAsync(context, CancellationToken.None);

            Assert.Contains(payloads, p => p.IsInitialState && p.Text == "first");

            await File.WriteAllTextAsync(file, "second");

            Assert.Equal("second", (await changed.Task.WaitAsync(Wait)).Text);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("/games/x/saves/*/achievements.json", "/games/x/saves/480/achievements.json", true)]
    [InlineData("/games/x/saves/*/achievements.json", "/games/x/saves/480/sub/achievements.json", false)]
    [InlineData("/games/x/**/achievements.json", "/games/x/a/b/achievements.json", true)]
    [InlineData("/games/x/**/achievements.json", "/games/x/achievements.json", true)]
    [InlineData("/games/x/stats.ini", "/games/x/stats.ini", true)]
    [InlineData("/games/x/stats.ini", "/games/x/other.ini", false)]
    public void WatchPatternsMatchPaths(string pattern, string path, bool expected)
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        string Local(string p) => Path.Combine(root, p.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));

        Assert.Equal(expected, new FileWatchBridge.WatchPattern(Local(pattern)).IsMatch(Local(path)));
    }

    [Fact]
    public void PlaceholdersAreFilled()
    {
        var gameId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var placeholders = new BridgePlaceholders(gameId, userId, "/games/x");

        Assert.Equal($"pipe-{gameId}-{userId}-{Environment.ProcessId}", placeholders.Resolve("pipe-{gameId}-{USERID}-{pid}"));
        Assert.Equal("/games/x/saves {unknown}", placeholders.Resolve("{installDir}/saves {unknown}"));
    }

    [Fact]
    public void LocalOverrideMergesOverTheServerProfile()
    {
        var server = new BridgeProfileDocument
        {
            Transport = BridgeTransportMode.NamedPipe,
            EndpointName = "server-pipe",
            FieldMappings = new() { ["achievement.apiName"] = "$.id", ["achievement.earned"] = "$.ok" },
            EnvironmentVariables = new() { ["LAPIS_GAME_ID"] = "{gameId}", ["LAPIS_DEBUG"] = "1" },
        };

        var merged = BridgeProfileStore.ApplyOverride(server, new LocalBridgeOverride
        {
            Enabled = true,
            Transport = BridgeTransportMode.LocalHttp,
            FieldMappings = new() { ["achievement.earned"] = "" },
            EnvironmentVariables = new() { ["LAPIS_DEBUG"] = "", ["LAPIS_EXTRA"] = "x" },
        });

        Assert.Equal(BridgeTransportMode.LocalHttp, merged.Transport);
        Assert.Equal("server-pipe", merged.EndpointName);
        Assert.Equal(new Dictionary<string, string> { ["achievement.apiName"] = "$.id" }, merged.FieldMappings);
        Assert.Equal(new Dictionary<string, string> { ["LAPIS_GAME_ID"] = "{gameId}", ["LAPIS_EXTRA"] = "x" }, merged.EnvironmentVariables);
        Assert.Equal(BridgeTransportMode.NamedPipe, server.Transport);
    }

    [Fact]
    public async Task ProcessStarterSetsTheEnvironmentAndLeavesTheStartToTheInnerStarter()
    {
        var startInfo = new ProcessStartInfo(OperatingSystem.IsWindows() ? "game.exe" : "/games/x/game") { UseShellExecute = true };
        var inner = new RecordingStarter();
        var starter = new BridgeEnvironmentProcessStarter(inner, new FakeEnvironment(new() { ["LAPIS_GAME_ID"] = "42" }).Runtime, NullLogger<BridgeEnvironmentProcessStarter>.Instance);

        await starter.StartAsync(new GameProcessStartContext(startInfo, Guid.Empty, "", null!, null!), CancellationToken.None);

        Assert.True(inner.Called);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal("42", startInfo.Environment["LAPIS_GAME_ID"]);
    }

    private static (GameBridgeContext Context, TaskCompletionSource<BridgePayload> Received) Context(string endpoint)
    {
        var received = new TaskCompletionSource<BridgePayload>(TaskCreationOptions.RunContinuationsAsynchronously);

        return (Context(endpoint, payload => received.TrySetResult(payload)), received);
    }

    private static GameBridgeContext Context(string endpoint, Action<BridgePayload> onPayload)
    {
        var gameId = Guid.NewGuid();

        return new GameBridgeContext
        {
            GameId = gameId,
            Profile = new BridgeProfileDocument { GameId = gameId },
            Settings = new JsonObject(),
            Endpoint = endpoint,
            ResolvePlaceholders = new BridgePlaceholders(gameId, null, null).Resolve,
            OnPayload = payload =>
            {
                onPayload(payload);
                return ValueTask.CompletedTask;
            },
        };
    }

    private sealed class RecordingStarter : IGameProcessStarter
    {
        public bool Called { get; private set; }

        public Task<StartedGameProcess> StartAsync(GameProcessStartContext context, CancellationToken cancellationToken)
        {
            Called = true;
            return Task.FromResult<StartedGameProcess>(null!);
        }
    }

    /// <summary>A runtime whose game already has a resolved environment, as after GameBeforeLaunchEvent.</summary>
    private sealed class FakeEnvironment(Dictionary<string, string> environment)
    {
        public BridgeRuntime Runtime { get; } = BridgeRuntimeTestAccess.WithEnvironment(Guid.Empty, environment);
    }
}

internal static class BridgeRuntimeTestAccess
{
    public static BridgeRuntime WithEnvironment(Guid gameId, Dictionary<string, string> environment)
    {
        var runtime = new BridgeRuntime(
            new ServiceCollection().BuildServiceProvider(),
            null!,
            null!,
            NullLogger<BridgeRuntime>.Instance);

        runtime.SetEnvironmentForTest(gameId, environment);

        return runtime;
    }
}
