using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>What a bridge test found.</summary>
public sealed record BridgeTestResult(bool Succeeded, string Message, IReadOnlyList<BridgeAchievementUnlock> Mapped);

/// <summary>
/// Tries a profile's transport end to end from Settings → Integrations: starts it on a test endpoint,
/// connects to it as a game would, sends a sample payload, and checks it arrives and maps. Nothing is
/// queued or sent to the server.
/// </summary>
public sealed class BridgeConnectionTester(BridgeRuntime runtime, ILogger<BridgeConnectionTester> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<BridgeTestResult> TestAsync(BridgeProfileDocument profile, string samplePayload, CancellationToken cancellationToken = default)
    {
        // Test what a launch would run: outside Windows, named pipes are served as Unix sockets
        profile = Compatibility.WineBridgeProfile.ForPlatform(profile, OperatingSystem.IsWindows());

        var plan = runtime.PlanBridges(profile, out var warnings);
        var transportKey = TransportBridge.KeyFor(profile.Transport);
        var transport = plan.FirstOrDefault(p => p.Bridge.Key == transportKey);

        if (transport.Bridge == null)
            return new BridgeTestResult(false, warnings.FirstOrDefault() ?? $"No bridge handles {profile.Transport}.", []);

        var testGameId = Guid.NewGuid();
        var placeholders = new BridgePlaceholders(testGameId, null, Path.GetTempPath());
        var received = new TaskCompletionSource<(IReadOnlyList<BridgeAchievementUnlock> Unlocks, string Text)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = transport.Settings;

        // Test on a private endpoint, so a game running under the real one isn't disturbed. A file watch
        // test watches a temp file rather than writing into the game's folder.
        var testProfile = BridgeProfileStore.Clone(profile);
        var testFile = Path.Combine(Path.GetTempPath(), $"lapis-bridge-test-{testGameId:N}.txt");

        testProfile.EndpointName = profile.Transport switch
        {
            BridgeTransportMode.NamedPipe => $"lapis-bridge-test-{testGameId:N}",
            BridgeTransportMode.UnixSocket => $"lapis-test-{testGameId:N}",
            BridgeTransportMode.LocalHttp => "0",
            _ => testFile,
        };
        settings = settings.DeepClone().AsObject();
        settings.Remove("endpoint");

        var stopwatch = Stopwatch.StartNew();
        IGameBridgeSession? session = null;

        try
        {
            session = await BridgeRuntime.StartBridgeAsync(transport.Bridge, settings, testProfile, placeholders, testGameId, null, Path.GetTempPath(),
                (unlocks, payload) =>
                {
                    if (!payload.IsInitialState)
                        received.TrySetResult((unlocks, payload.Text));

                    return Task.CompletedTask;
                },
                logger, cancellationToken);

            await SendAsync(profile.Transport, session.Endpoint, samplePayload, cancellationToken);

            var arrived = await received.Task.WaitAsync(Timeout, cancellationToken);
            stopwatch.Stop();

            var message = $"{profile.Transport} works: the sample arrived in {stopwatch.ElapsedMilliseconds} ms";
            message += arrived.Unlocks.Count == 0
                ? " but the field mappings found no achievement unlock in it."
                : $" and maps to {string.Join(", ", arrived.Unlocks.Select(u => u.ApiName))}.";

            if (profile.Transport == BridgeTransportMode.FileWatch && profile.EndpointName is { Length: > 0 } real)
                message += $" Games' files will be watched at {placeholders.Resolve(real)}.";

            if (warnings.Count > 0)
                message += " " + string.Join(" ", warnings);

            return new BridgeTestResult(true, message, arrived.Unlocks);
        }
        catch (TimeoutException)
        {
            return new BridgeTestResult(false, $"{profile.Transport}: the listener started at {session?.Endpoint} but the sample didn't arrive within {Timeout.TotalSeconds:0} s.", []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Bridge test failed");
            return new BridgeTestResult(false, $"{profile.Transport} failed: {ex.Message}", []);
        }
        finally
        {
            if (session != null)
                await session.DisposeAsync();

            try
            {
                File.Delete(testFile);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Plays the game's part: connects to the listener and sends <paramref name="payload"/>.</summary>
    private static async Task SendAsync(BridgeTransportMode mode, string endpoint, string payload, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        // Line-based transports take one document per line
        var line = string.Join(' ', payload.Split('\n').Select(l => l.Trim())) + "\n";

        switch (mode)
        {
            case BridgeTransportMode.NamedPipe:
                await using (var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.Out, PipeOptions.Asynchronous))
                {
                    await pipe.ConnectAsync(timeout.Token);
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(line), timeout.Token);
                    await pipe.FlushAsync(timeout.Token);
                }
                break;

            case BridgeTransportMode.UnixSocket:
                using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), timeout.Token);
                    await socket.SendAsync(Encoding.UTF8.GetBytes(line), SocketFlags.None, timeout.Token);
                    socket.Shutdown(SocketShutdown.Send);
                }
                break;

            case BridgeTransportMode.LocalHttp:
                using (var http = new HttpClient { Timeout = Timeout })
                {
                    using var response = await http.PostAsync(endpoint, new StringContent(payload, Encoding.UTF8, "application/json"), timeout.Token);
                    response.EnsureSuccessStatusCode();
                }
                break;

            case BridgeTransportMode.FileWatch:
                await File.WriteAllTextAsync(endpoint, payload, timeout.Token);
                break;
        }
    }

    /// <summary>A sample payload that the default field mappings read as one unlock.</summary>
    public static string DefaultSample => new JsonObject
    {
        ["apiName"] = "LAPIS_TEST",
        ["unlockedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
    }.ToJsonString();
}
