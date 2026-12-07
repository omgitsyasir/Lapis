using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges.Transports;

/// <summary>
/// Listens on a named pipe (<c>\\.\pipe\{endpoint}</c> on Windows; .NET maps it to a socket in the temp
/// folder elsewhere) for newline-delimited JSON. Any number of clients may connect, one after another or
/// at once.
/// </summary>
public sealed class NamedPipeBridge(ILogger<NamedPipeBridge> logger) : TransportBridge
{
    public override BridgeTransportMode Mode => BridgeTransportMode.NamedPipe;

    public override string Description => "Newline-delimited JSON over a named pipe.";

    public override Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
    {
        var name = NormalizeName(ResolveEndpoint(context, "lapis-bridge-{gameId}"));
        var cancellation = new CancellationTokenSource();
        var clients = new ConcurrentBag<Task>();

        // Create the first instance now, so a name already in use fails the start rather than the loop
        var first = Create(name);

        var loop = Task.Run(async () =>
        {
            var server = first;

            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    server ??= Create(name);
                    await server.WaitForConnectionAsync(cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Named pipe bridge {Pipe} stopped accepting connections", name);
                    server?.Dispose();
                    break;
                }

                var connected = server;
                server = null;

                clients.Add(Task.Run(async () =>
                {
                    await using (connected)
                        await ReadLinesAsync(connected, context, logger, cancellation.Token);
                }));
            }
        });

        logger.LogInformation("Bridge listening on named pipe {Pipe} for game {GameId}", name, context.GameId);

        return Task.FromResult<IGameBridgeSession>(new ListenerSession(name, cancellation, async () =>
        {
            await loop;
            await Task.WhenAll(clients.ToArray());
        }));
    }

    /// <summary>Accepts a bare name or a full <c>\\.\pipe\name</c> path.</summary>
    public static string NormalizeName(string endpoint)
    {
        const string prefix = @"\\.\pipe\";

        return endpoint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? endpoint[prefix.Length..] : endpoint;
    }

    private static NamedPipeServerStream Create(string name) => new(
        name,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous);
}
