namespace Lapis.Launcher.Core.P2P;

/// <summary>A LAN game's UDP ports being carried between peers.</summary>
/// <param name="SessionId">Stable name of the session (the service name on the mesh).</param>
/// <param name="LocalPorts">Where the local game's traffic goes in (host) or comes out (client).</param>
public sealed record CoopSession(string SessionId, string CatalogKey, bool IsHost, string PeerId, IReadOnlyList<int> LocalPorts);

/// <summary>
/// LAN co-op over the mesh: a host exposes the game's UDP ports (and its discovery broadcasts) to chosen peers as
/// datagram tunnels; each client binds the same ports on loopback and bridges discovery, so the game's own LAN
/// browser finds the host. Fails soft: a sidecar without the services build reports <c>null</c>.
/// </summary>
public interface ICoopBridge
{
    /// <param name="ports">The game's UDP ports (a game's LAN port, its discovery port).</param>
    Task<CoopSession?> HostAsync(string catalogKey, IReadOnlyList<int> ports, IReadOnlyList<string> peerIds, CancellationToken cancellationToken = default);

    Task<CoopSession?> JoinAsync(string catalogKey, string hostPeerId, IReadOnlyList<int> ports, CancellationToken cancellationToken = default);

    Task<bool> EndAsync(string sessionId, CancellationToken cancellationToken = default);

    IReadOnlyList<CoopSession> Sessions { get; }
}
