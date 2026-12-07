using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges.Transports;

/// <summary>
/// A loopback-only HTTP listener: each <c>POST</c> body is one payload (JSON or INI). The endpoint is a
/// port, or a <c>http://127.0.0.1:port/path</c> URL to also fix the path; anything else (or port 0) takes a
/// free port, which the profile can pass on through the <c>{endpoint}</c> placeholder. <c>GET</c> answers
/// 200 so a game can check the launcher is there. Plain sockets rather than <c>HttpListener</c>, which
/// needs a URL reservation on Windows.
/// </summary>
public sealed class LocalHttpBridge(ILogger<LocalHttpBridge> logger) : TransportBridge
{
    private const int MaxBodyBytes = 1024 * 1024;

    public override BridgeTransportMode Mode => BridgeTransportMode.LocalHttp;

    public override string Description => "HTTP POST to a loopback port; each body is one payload.";

    public override Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken)
    {
        var (port, path) = ParseEndpoint(ResolveEndpoint(context, "0"));

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();

        var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var endpoint = $"http://127.0.0.1:{actualPort}{path}";
        var cancellation = new CancellationTokenSource();
        var clients = new ConcurrentBag<Task>();

        var loop = Task.Run(async () =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                TcpClient client;

                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "HTTP bridge {Endpoint} stopped accepting connections", endpoint);
                    break;
                }

                clients.Add(Task.Run(() => HandleAsync(client, path, context, cancellation.Token)));
            }
        });

        logger.LogInformation("Bridge listening on {Endpoint} for game {GameId}", endpoint, context.GameId);

        return Task.FromResult<IGameBridgeSession>(new ListenerSession(endpoint, cancellation, async () =>
        {
            listener.Stop();
            await loop;
            await Task.WhenAll(clients.ToArray());
        }));
    }

    /// <summary>A port, or a loopback URL; anything else listens on a free port at <c>/</c>.</summary>
    public static (int Port, string Path) ParseEndpoint(string endpoint)
    {
        if (int.TryParse(endpoint, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 0 and <= 65535)
            return (port, "/");

        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)
            return (uri.IsDefaultPort ? 0 : uri.Port, uri.AbsolutePath);

        return (0, "/");
    }

    private async Task HandleAsync(TcpClient client, string path, GameBridgeContext context, CancellationToken cancellationToken)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            var stream = client.GetStream();
            var (method, target, headers) = await ReadHeadAsync(stream, timeout.Token);

            var requestPath = target.Split('?', 2)[0];

            if (!string.Equals(requestPath.TrimEnd('/'), path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                await RespondAsync(stream, 404, "Not Found", timeout.Token);
                return;
            }

            if (method == "GET" || method == "HEAD")
            {
                await RespondAsync(stream, 200, "OK", timeout.Token);
                return;
            }

            if (method != "POST" && method != "PUT")
            {
                await RespondAsync(stream, 405, "Method Not Allowed", timeout.Token);
                return;
            }

            if (!headers.TryGetValue("content-length", out var lengthText)
                || !int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
                || length > MaxBodyBytes)
            {
                await RespondAsync(stream, 411, "Length Required", timeout.Token);
                return;
            }

            var body = new byte[length];
            await stream.ReadExactlyAsync(body, timeout.Token);

            await context.OnPayload(new BridgePayload(Encoding.UTF8.GetString(body)));
            await RespondAsync(stream, 204, "No Content", timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or FormatException or EndOfStreamException)
        {
            logger.LogDebug(ex, "An HTTP bridge request was dropped");
        }
    }

    /// <summary>Reads the request line and headers, byte by byte up to the blank line so the body is left unread.</summary>
    private static async Task<(string Method, string Target, Dictionary<string, string> Headers)> ReadHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var head = new StringBuilder();
        var buffer = new byte[1];

        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(buffer, cancellationToken) == 0)
                throw new EndOfStreamException();

            head.Append((char)buffer[0]);

            if (head.Length > 16 * 1024)
                throw new FormatException("Request head too long.");
        }

        var lines = head.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var requestLine = lines[0].Split(' ');

        if (requestLine.Length < 2)
            throw new FormatException("Bad request line.");

        var headers = lines.Skip(1)
            .Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.Last()[1].Trim());

        return (requestLine[0].ToUpperInvariant(), requestLine[1], headers);
    }

    private static async Task RespondAsync(Stream stream, int status, string reason, CancellationToken cancellationToken)
    {
        var response = $"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nX-Lapis-Bridge: 1\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken);
    }
}
