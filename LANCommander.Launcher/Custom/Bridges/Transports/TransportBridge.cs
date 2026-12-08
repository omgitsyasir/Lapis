using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges.Transports;

/// <summary>
/// What every transport bridge shares: its key follows the profile's <see cref="BridgeTransportMode"/>,
/// and its settings may name its own <c>endpoint</c> and <c>fieldMappings</c>, so a profile can run a
/// second transport (a Goldberg <c>achievements.json</c> watch beside a pipe, say) with its own format.
/// </summary>
public abstract class TransportBridge : IGameBridge
{
    public abstract BridgeTransportMode Mode { get; }

    public string Key => KeyFor(Mode);

    public abstract string Description { get; }

    public JsonObject SettingsSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["endpoint"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Where to listen; the profile's endpoint when omitted. Placeholders are filled in.",
            },
            ["fieldMappings"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "This bridge's own field mappings, merged over the profile's.",
            },
        },
    };

    public abstract Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken);

    /// <summary>The bridge key for a transport: <c>transport.named-pipe</c>, <c>transport.unix-socket</c>, <c>transport.local-http</c>, <c>transport.file-watch</c>.</summary>
    public static string KeyFor(BridgeTransportMode mode) => mode switch
    {
        BridgeTransportMode.NamedPipe => "transport.named-pipe",
        BridgeTransportMode.UnixSocket => "transport.unix-socket",
        BridgeTransportMode.LocalHttp => "transport.local-http",
        BridgeTransportMode.FileWatch => "transport.file-watch",
        _ => "transport." + mode.ToString().ToLowerInvariant(),
    };

    /// <summary>The endpoint with placeholders filled, or <paramref name="fallback"/> when the profile gives none.</summary>
    protected static string ResolveEndpoint(GameBridgeContext context, string fallback)
    {
        var endpoint = string.IsNullOrWhiteSpace(context.Endpoint) ? fallback : context.Endpoint.Trim();

        return context.ResolvePlaceholders(endpoint);
    }

    /// <summary>
    /// Reads newline-delimited payloads (one JSON document per line) from a connected stream until it
    /// closes, handing each to the host. A blank line is ignored. <paramref name="connection"/>, on a
    /// duplex transport, travels with each payload so the host can reply to that client.
    /// </summary>
    protected static async Task ReadLinesAsync(Stream stream, GameBridgeContext context, ILogger logger, CancellationToken cancellationToken,
        IGameBridgeConnection? connection = null)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;

            try
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                break;
            }

            if (line == null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                await context.OnPayload(new BridgePayload(line, Connection: connection));
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "A bridge payload couldn't be handled");
            }
        }
    }

    /// <summary>
    /// Serves one connected client both ways: greets it through <see cref="GameBridgeContext.OnConnected"/>,
    /// then reads its lines until it disconnects, while the session can write to it.
    /// </summary>
    protected static async Task ServeClientAsync(Stream stream, DuplexListenerSession session, GameBridgeContext context, ILogger logger, CancellationToken cancellationToken)
    {
        await using var connection = new ClientConnection(stream, session.NextClientId());

        session.Add(connection);

        try
        {
            if (context.OnConnected != null)
            {
                try
                {
                    await context.OnConnected(connection);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Greeting bridge client {Client} failed", connection.Id);
                }
            }

            await ReadLinesAsync(stream, context, logger, cancellationToken, connection);
        }
        finally
        {
            session.Remove(connection);
        }
    }

    /// <summary>One connected client of a duplex transport. Writes are serialized; a failed write marks it gone.</summary>
    protected sealed class ClientConnection(Stream stream, string id) : IGameBridgeConnection, IAsyncDisposable
    {
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
        private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);

        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private volatile bool _closed;

        public string Id { get; } = id;

        public async ValueTask<bool> SendAsync(string message, CancellationToken cancellationToken = default)
        {
            if (_closed || string.IsNullOrEmpty(message))
                return false;

            // One message is one line: a newline inside would split it for the reader
            var bytes = Utf8.GetBytes(message.Replace("\r", "").Replace("\n", " ") + "\n");

            try
            {
                await _writeLock.WaitAsync(cancellationToken);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            // No flush: pipe and socket writes aren't buffered, and a pipe's flush waits until the client
            // has read everything. A client that doesn't read at all (one that only sends) fills the
            // buffer and times out; it's written to no more.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(WriteTimeout);

            try
            {
                await stream.WriteAsync(bytes, timeout.Token);

                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _closed = true;
                return false;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException or System.Net.Sockets.SocketException)
            {
                _closed = true;
                return false;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            _closed = true;
            return stream.DisposeAsync();
        }
    }

    /// <summary>A started duplex transport: tracks its clients so the host can write to them.</summary>
    protected sealed class DuplexListenerSession(string endpoint, CancellationTokenSource cancellation) : IDuplexGameBridgeSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClientConnection> _clients = new();
        private int _nextId;

        public string Endpoint { get; } = endpoint;

        /// <summary>Set once the transport's loop is running: what disposing waits for.</summary>
        public Func<Task> Stop { get; set; } = () => Task.CompletedTask;

        public int ConnectedClients => _clients.Count;

        internal string NextClientId() => $"client-{Interlocked.Increment(ref _nextId)}";

        internal void Add(ClientConnection client) => _clients[client.Id] = client;

        internal void Remove(ClientConnection client) => _clients.TryRemove(client.Id, out _);

        public async ValueTask<int> SendAsync(string message, CancellationToken cancellationToken = default)
        {
            var sent = 0;

            foreach (var client in _clients.Values)
            {
                if (await client.SendAsync(message, cancellationToken))
                    sent++;
            }

            return sent;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await cancellation.CancelAsync();
                await Stop();
            }
            catch
            {
                // Shutting down; nothing left to report to
            }
            finally
            {
                cancellation.Dispose();
            }
        }
    }

    /// <summary>A started transport: cancels its loop and waits for it on dispose.</summary>
    protected sealed class ListenerSession(string endpoint, CancellationTokenSource cancellation, Func<Task> stop) : IGameBridgeSession
    {
        public string Endpoint { get; } = endpoint;

        public async ValueTask DisposeAsync()
        {
            try
            {
                await cancellation.CancelAsync();
                await stop();
            }
            catch
            {
                // Shutting down; nothing left to report to
            }
            finally
            {
                cancellation.Dispose();
            }
        }
    }
}
