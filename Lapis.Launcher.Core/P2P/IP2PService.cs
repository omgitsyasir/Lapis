using Lapis.Launcher.Core.Catalog;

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

/// <param name="InstallDirectory">The game's folder. An overlay on it is left out of what's shared (the base is).</param>
/// <param name="TreeHash">The base layer's tree hash; the share is named by it.</param>
/// <param name="PeerIds">The peers that may pull it; none for nobody yet. Restricted peers only ever see shares named here.</param>
public sealed record ShareGameRequest(CatalogKey Key, string Title, string TreeHash, string InstallDirectory, long SizeBytes, IReadOnlyList<string> PeerIds);

/// <summary>A peer offering to push a game here; never accepted without the player's approval, a folder and a space check.</summary>
/// <param name="TreeHash">Empty when the offer doesn't carry one (a pushed folder carries its name only).</param>
public sealed record TransferOffer(string OfferId, string FromPeerId, string CatalogKey, string Title, string TreeHash, long SizeBytes, DateTime OfferedOn);

/// <summary>The outcome of approving or rejecting an offer.</summary>
public sealed record OfferResult(bool Ok, string? Problem = null)
{
    public static readonly OfferResult Success = new(true);
}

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

    /// <summary>This device's id on the mesh, once running.</summary>
    string? DeviceId { get; }

    event EventHandler? StatusChanged;

    /// <summary>A peer was paired, removed, changed role, or went on or offline.</summary>
    event EventHandler? PeersChanged;

    /// <summary>An offer arrived or was settled.</summary>
    event EventHandler? OffersChanged;

    Task<IReadOnlyList<PeerInfo>> ListPeersAsync(CancellationToken cancellationToken = default);

    /// <summary>A <c>lapis://pair?...</c> link (also shown as a QR code) another device opens to pair. The peer joins as <c>restricted</c> and gets <paramref name="role"/> when pairing completes.</summary>
    Task<string?> CreatePairingLinkAsync(PeerRole role, CancellationToken cancellationToken = default);

    Task<PeerInfo?> AcceptPairingAsync(string link, CancellationToken cancellationToken = default);

    Task<bool> SetRoleAsync(string peerId, PeerRole role, CancellationToken cancellationToken = default);

    /// <summary>The games this device shares (the ones visible to <paramref name="peerId"/> when given).</summary>
    Task<IReadOnlyList<GameShare>> ListSharesAsync(string? peerId = null, CancellationToken cancellationToken = default);

    /// <summary>Shares a game's base layer with the peers named; null when it can't be (no sidecar, no tree hash).</summary>
    Task<GameShare?> ShareGameAsync(ShareGameRequest request, CancellationToken cancellationToken = default);

    Task<bool> UnshareGameAsync(string shareId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferOffer>> ListOffersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Accepts an offer into <paramref name="destination"/> (a folder with room for it) or rejects it. Accepting
    /// without a folder, or into one without enough free space, fails with the reason and leaves the offer open.
    /// </summary>
    Task<OfferResult> RespondToOfferAsync(string offerId, bool accept, string? destination, CancellationToken cancellationToken = default);
}
