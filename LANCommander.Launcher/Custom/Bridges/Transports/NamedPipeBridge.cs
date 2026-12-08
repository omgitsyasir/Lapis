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
/// at once. Duplex: the launcher writes lines back on the same pipe (<c>state.sync</c> on connect, say).
/// </summary>
public sealed class NamedPipeBridge(ILogger<NamedPipeBridge> logger) : TransportBridge
{
    public override BridgeTransportMode Mode => BridgeTransportMode.NamedPipe;

    public override string Description => "Newline-delimited JSON over a named pipe, both ways.";

    public override Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
    {
        var name = NormalizeName(ResolveEndpoint(context, "lapis-bridge-{gameId}"));
        var cancellation = new CancellationTokenSource();
        var clients = new ConcurrentBag<Task>();
        var session = new DuplexListenerSession(name, cancellation);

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

                clients.Add(Task.Run(() => ServeClientAsync(connected, session, context, logger, cancellation.Token)));
            }
        });

        logger.LogInformation("Bridge listening on named pipe {Pipe} for game {GameId}", name, context.GameId);

        session.Stop = async () =>
        {
            await loop;
            await Task.WhenAll(clients.ToArray());
        };

        return Task.FromResult<IGameBridgeSession>(session);
    }

    /// <summary>Accepts a bare name or a full <c>\\.\pipe\name</c> path.</summary>
    public static string NormalizeName(string endpoint)
    {
        const string prefix = @"\\.\pipe\";

        return endpoint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? endpoint[prefix.Length..] : endpoint;
    }

    /// <summary>Room for messages to the game while it isn't reading; with no buffer a write waits for the read.</summary>
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Only this user's processes may connect, and creating the pipe fails when another user already owns the name,
    /// so nobody else can feed the launcher unlocks, read its <c>state.sync</c>, or stand in for it.
    /// </summary>
    internal const PipeOptions ServerOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private static NamedPipeServerStream Create(string name) => new(
        name,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        ServerOptions,
        BufferSize,
        BufferSize);
}
