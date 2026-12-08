using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges.Transports;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>
/// A Windows game under Proton or Wine opens <c>\\.\pipe\{name}</c> inside Wine, which a Linux launcher can't
/// listen on. For such a launch the profile's named pipes become Unix sockets of the same name
/// (<c>$XDG_RUNTIME_DIR/{name}.sock</c>), and <see cref="WinePipeRelayProcess"/> joins each pipe to its socket.
/// </summary>
public static class WineBridgeProfile
{
    public const string DefaultEndpoint = "lapis-bridge-{gameId}";

    private static readonly string PipeKey = TransportBridge.KeyFor(BridgeTransportMode.NamedPipe);
    private static readonly string SocketKey = TransportBridge.KeyFor(BridgeTransportMode.UnixSocket);

    /// <summary>Whether the profile listens on a named pipe: its transport, or a <c>transport.named-pipe</c> entry.</summary>
    public static bool UsesNamedPipe(BridgeProfileDocument profile)
        => profile.Transport == BridgeTransportMode.NamedPipe || profile.Bridges.Any(b => b.Bridge == PipeKey);

    /// <summary>
    /// The profile as this OS can serve it. Outside Windows a named pipe is never what a game connects to: .NET
    /// would listen on <c>/tmp/CoreFxPipe_{name}</c>, while gbe_fork's POSIX build (and anything following
    /// <see cref="Bridges.Transports.UnixSocketBridge"/>) opens <c>$XDG_RUNTIME_DIR/{name}.sock</c>. So there every
    /// named pipe becomes the Unix socket of the same name, for native games as for Wine ones (which reach it
    /// through the relay).
    /// </summary>
    public static BridgeProfileDocument ForPlatform(BridgeProfileDocument profile, bool isWindows)
        => isWindows || !UsesNamedPipe(profile) ? profile : ForRelay(profile);

    /// <summary>A copy with every named pipe a Unix socket, pipe paths (<c>\\.\pipe\x</c>) cut to their names.</summary>
    public static BridgeProfileDocument ForRelay(BridgeProfileDocument profile)
    {
        var copy = new BridgeProfileDocument
        {
            SchemaVersion = profile.SchemaVersion,
            GameId = profile.GameId,
            UpdatedOn = profile.UpdatedOn,
            Transport = profile.Transport == BridgeTransportMode.NamedPipe ? BridgeTransportMode.UnixSocket : profile.Transport,
            EndpointName = profile.Transport == BridgeTransportMode.NamedPipe && !string.IsNullOrWhiteSpace(profile.EndpointName)
                ? NamedPipeBridge.NormalizeName(profile.EndpointName.Trim())
                : profile.EndpointName,
            FieldMappings = new Dictionary<string, string>(profile.FieldMappings, profile.FieldMappings.Comparer),
            EnvironmentVariables = new Dictionary<string, string>(profile.EnvironmentVariables, profile.EnvironmentVariables.Comparer),
            Bridges = profile.Bridges.Select(entry =>
            {
                var settings = entry.Settings?.DeepClone().AsObject();

                if (entry.Bridge != PipeKey)
                    return new BridgeProfileEntry { Bridge = entry.Bridge, Settings = settings };

                if (settings?["endpoint"] is JsonValue value && value.TryGetValue<string>(out var endpoint) && !string.IsNullOrWhiteSpace(endpoint))
                    settings["endpoint"] = NamedPipeBridge.NormalizeName(endpoint.Trim());

                return new BridgeProfileEntry { Bridge = SocketKey, Settings = settings };
            }).ToList(),
        };

        return copy;
    }

    /// <summary>The pipe path a game inside Wine opens for a name.</summary>
    public static string PipePath(string pipeName) => @"\\.\pipe\" + pipeName;
}
