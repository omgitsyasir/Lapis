using System.Text.Json;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>
/// LAN co-op over <c>lapis-p2p</c>: the host exposes a game's UDP ports to the chosen peers as datagram services
/// (unreliable QUIC datagrams, so a late packet is dropped, not queued) and a <i>bridge</i> carries the game's LAN
/// discovery broadcasts; a joining client binds the same ports on loopback for the host's services and bridges
/// the same discovery port, so the game's own LAN browser finds the host. One service per port, named from the
/// game; a session is ended by removing what it made. Fails soft (<c>null</c> / <c>false</c>, logged).
/// </summary>
public sealed class P2PCoopBridge(P2PDaemon daemon, P2PService service, ILogger<P2PCoopBridge>? logger = null) : ICoopBridge
{
    public const int MaxPorts = 16;

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public IReadOnlyList<CoopSession> Sessions
    {
        get
        {
            lock (_lock)
                return _sessions.Values.Select(s => s.Info).ToList();
        }
    }

    public static string ServiceFor(string baseName, int port) => $"{baseName}-{port}";

    public async Task<CoopSession?> HostAsync(string catalogKey, IReadOnlyList<int> ports, IReadOnlyList<string> peerIds, CancellationToken cancellationToken = default)
    {
        if (daemon.Client is not { } client || !ValidPorts(ports) || peerIds.Count == 0)
            return null;

        var name = P2PNames.CoopService(catalogKey);
        var forwards = new List<string>();

        try
        {
            foreach (var port in ports)
                await client.ServiceExposeAsync(new P2PServiceExpose(ServiceFor(name, port), $"127.0.0.1:{port}", ["udp"], peerIds.ToList(), "datagram"), cancellationToken);

            // The game's discovery broadcasts reach the clients' LANs too
            await UpsertBridgeAsync(name, ports[0], peerIds, add: true, cancellationToken);

            var session = new CoopSession(name, catalogKey, true, string.Join(',', peerIds), ports.ToList());
            lock (_lock)
                _sessions[name] = new Session(session, ports.Select(p => ServiceFor(name, p)).ToList(), forwards);

            return session;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            logger?.LogWarning(ex, "[P2P] A co-op host session couldn't be started");
            await RollbackAsync(client, ports.Select(p => ServiceFor(name, p)), forwards);
            return null;
        }
    }

    public async Task<CoopSession?> JoinAsync(string catalogKey, string hostPeerId, IReadOnlyList<int> ports, CancellationToken cancellationToken = default)
    {
        if (daemon.Client is not { } client || !ValidPorts(ports))
            return null;

        var name = P2PNames.CoopService(catalogKey);
        var forwards = new List<string>();

        try
        {
            foreach (var port in ports)
            {
                var forward = await client.ServiceConnectAsync(hostPeerId, ServiceFor(name, port), ["udp"], $"127.0.0.1:{port}", "datagram", cancellationToken);

                if (forward != null)
                    forwards.Add(forward.Id);
            }

            await UpsertBridgeAsync(name, ports[0], [hostPeerId], add: true, cancellationToken);

            var session = new CoopSession(name, catalogKey, false, hostPeerId, ports.ToList());
            lock (_lock)
                _sessions[name] = new Session(session, [], forwards);

            return session;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            logger?.LogWarning(ex, "[P2P] A co-op session couldn't be joined");
            await RollbackAsync(client, [], forwards);
            return null;
        }
    }

    public async Task<bool> EndAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        Session? session;

        lock (_lock)
            _sessions.Remove(sessionId, out session);

        if (session == null || daemon.Client is not { } client)
            return session != null;

        await RollbackAsync(client, session.Services, session.Forwards);

        try
        {
            await UpsertBridgeAsync(sessionId, session.Info.LocalPorts[0], [], add: false, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            logger?.LogDebug(ex, "[P2P] A co-op bridge couldn't be removed");
        }

        return true;
    }

    private async Task UpsertBridgeAsync(string name, int port, IReadOnlyList<string> peers, bool add, CancellationToken ct)
        => await service.WithConfigAsync(async client =>
        {
            var current = await client.ConfigGetAsync("bridges", ct);
            var bridges = new List<P2PBridgeConfig>();

            if (current.ValueKind == JsonValueKind.Array)
                foreach (var item in current.EnumerateArray())
                    bridges.Add(new P2PBridgeConfig(
                        item.GetProperty("name").GetString() ?? "",
                        item.TryGetProperty("port", out var p) && p.TryGetInt32(out var pn) ? pn : 0,
                        item.TryGetProperty("peers", out var ps) && ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : []));

            bridges.RemoveAll(b => b.Name == name);

            if (add)
                bridges.Add(new P2PBridgeConfig(name, port, peers.ToList()));

            await client.ConfigSetAsync("bridges", bridges.Select(b => new { name = b.Name, port = b.Port, peers = b.Peers }), ct);
            return true;
        }, ct);

    private static async Task RollbackAsync(P2PClient client, IEnumerable<string> services, IEnumerable<string> forwards)
    {
        foreach (var name in services)
            try { await client.ServiceUnexposeAsync(name); } catch (Exception) { /* best effort */ }

        foreach (var id in forwards)
            try { await client.ServiceDisconnectAsync(id); } catch (Exception) { /* best effort */ }
    }

    /// <summary>1 to <see cref="MaxPorts"/> distinct UDP ports.</summary>
    public static bool ValidPorts(IReadOnlyList<int> ports) => ports.Count is > 0 and <= MaxPorts && ports.All(p => p is > 0 and <= 65535) && ports.Distinct().Count() == ports.Count;

    private sealed record Session(CoopSession Info, IReadOnlyList<string> Services, IReadOnlyList<string> Forwards);
}
