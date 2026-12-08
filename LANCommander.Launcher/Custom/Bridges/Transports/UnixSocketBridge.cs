using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges.Transports;

/// <summary>
/// Listens on a Unix domain socket for newline-delimited JSON: the native choice on Linux and SteamOS, and
/// what Proton games reach through Wine's AF_UNIX support. Also works on Windows 10 and later. A bare name
/// becomes <c>$XDG_RUNTIME_DIR/{name}.sock</c> (the temp folder when that isn't set). Duplex, like
/// <see cref="NamedPipeBridge"/>.
/// </summary>
public sealed class UnixSocketBridge(ILogger<UnixSocketBridge> logger) : TransportBridge
{
    public override BridgeTransportMode Mode => BridgeTransportMode.UnixSocket;

    public override string Description => "Newline-delimited JSON over a Unix domain socket, both ways.";

    public override Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
    {
        var path = ResolvePath(ResolveEndpoint(context, "lapis-bridge-{gameId}"));

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // A socket file left by a launcher that didn't shut down cleanly would make the bind fail
        if (File.Exists(path))
            File.Delete(path);

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(8);

        var cancellation = new CancellationTokenSource();
        var clients = new ConcurrentBag<Task>();
        var session = new DuplexListenerSession(path, cancellation);

        var loop = Task.Run(async () =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                Socket client;

                try
                {
                    client = await listener.AcceptAsync(cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Unix socket bridge {Path} stopped accepting connections", path);
                    break;
                }

                clients.Add(Task.Run(() => ServeClientAsync(new NetworkStream(client, ownsSocket: true), session, context, logger, cancellation.Token)));
            }
        });

        logger.LogInformation("Bridge listening on Unix socket {Path} for game {GameId}", path, context.GameId);

        session.Stop = async () =>
        {
            listener.Dispose();
            await loop;
            await Task.WhenAll(clients.ToArray());

            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        };

        return Task.FromResult<IGameBridgeSession>(session);
    }

    /// <summary>A rooted path stays; a bare name goes in the runtime directory, with <c>.sock</c> added when it has no extension.</summary>
    public static string ResolvePath(string endpoint)
    {
        if (Path.IsPathRooted(endpoint))
            return endpoint;

        var directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && Directory.Exists(runtime)
            ? runtime
            : Path.GetTempPath();

        // Same test as gbe_fork's resolve_endpoint: ".sock" only when the name has no dot at all
        var name = endpoint.Contains('.') ? endpoint : endpoint + ".sock";

        return Path.Combine(directory, name);
    }
}
