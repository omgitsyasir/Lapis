namespace Lapis.Launcher.Core.P2P;

public enum PeerRole
{
    /// <summary>Friends by default: sees only the shares exposed to it; every push it makes is approved here.</summary>
    Restricted,

    /// <summary>The player's own devices.</summary>
    Full,

    /// <summary>The player's own server or admin device.</summary>
    Admin,
}

public sealed record PeerInfo(string PeerId, string Name, PeerRole Role, bool Online, DateTime? LastSeenOn = null);

/// <param name="TreeHash">The base layer's <c>lapis-tree-v1</c> hash being shared; peers match on it, never titles.</param>
public sealed record GameShare(string ShareId, string CatalogKey, string Title, string TreeHash, long SizeBytes, IReadOnlyList<string> VisibleTo);

/// <summary>A peer offering to push a game here; never accepted without the player's approval, a folder and a space check.</summary>
public sealed record TransferOffer(string OfferId, string FromPeerId, string CatalogKey, string Title, string TreeHash, long SizeBytes, DateTime OfferedOn);

public enum P2PStatus
{
    /// <summary>The <c>lapis-p2p</c> binary isn't installed: P2P features are absent, not broken.</summary>
    Unavailable,
    Starting,
    Running,

    /// <summary>The sidecar's protocol version doesn't match.</summary>
    Incompatible,
    Failed,
}

/// <summary>
/// The <c>lapis-p2p</c> sidecar (a Go process over JSON-RPC 2.0 on a local socket, <c>v1.*</c>): pairing, peer
/// roles, shares, incoming offers, multi-source swarming keyed on tree hashes. Optional: without the binary,
/// <see cref="Status"/> is <see cref="P2PStatus.Unavailable"/> and every call returns empty. Roles are enforced
/// by the sidecar and never widened on a peer's request.
/// </summary>
public interface IP2PService
{
    P2PStatus Status { get; }

    event EventHandler? StatusChanged;

    Task<IReadOnlyList<PeerInfo>> ListPeersAsync(CancellationToken cancellationToken = default);

    /// <summary>A <c>lapis://pair?...</c> link (also shown as a QR code) another device opens to pair.</summary>
    Task<string?> CreatePairingLinkAsync(PeerRole role, CancellationToken cancellationToken = default);

    Task<PeerInfo?> AcceptPairingAsync(string link, CancellationToken cancellationToken = default);

    Task<bool> SetRoleAsync(string peerId, PeerRole role, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GameShare>> ListSharesAsync(string? peerId = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferOffer>> ListOffersAsync(CancellationToken cancellationToken = default);

    Task<bool> RespondToOfferAsync(string offerId, bool accept, string? destination, CancellationToken cancellationToken = default);
}
