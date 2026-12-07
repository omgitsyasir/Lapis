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
    /// closes, handing each to the host. A blank line is ignored.
    /// </summary>
    protected static async Task ReadLinesAsync(Stream stream, GameBridgeContext context, ILogger logger, CancellationToken cancellationToken)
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
                await context.OnPayload(new BridgePayload(line));
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "A bridge payload couldn't be handled");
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
