using System.Text.Json;

namespace Lapis.Launcher.Drivers.P2P.Rpc;

/// <summary>The sidecar's <c>v1.*</c> methods, typed. Method names and parameters are those of lapis-p2p v0.1.0 (<c>lapis-p2p schema rpc</c>).</summary>
public sealed class P2PClient(JsonRpcClient rpc)
{
    public JsonRpcClient Rpc => rpc;

    public Task<P2PNodeStatus?> StatusAsync(CancellationToken ct = default) => rpc.CallAsync<P2PNodeStatus>("v1.status", null, ct);

    public Task<P2PCapabilities?> CapabilitiesAsync(CancellationToken ct = default) => rpc.CallAsync<P2PCapabilities>("v1.capabilities", null, ct);

    /// <summary>Starts events for <paramref name="types"/> (prefixes like <c>peer.*</c> allowed); they arrive through <see cref="JsonRpcClient.EventReceived"/>.</summary>
    public Task SubscribeAsync(IReadOnlyList<string> types, CancellationToken ct = default) => rpc.CallAsync("v1.events.subscribe", new { types, buffer = 256 }, ct);

    public async Task<IReadOnlyList<P2PPeer>> PeersAsync(CancellationToken ct = default) => await rpc.CallAsync<List<P2PPeer>>("v1.peers.list", null, ct) ?? [];

    public Task<P2PPeer?> PeerSetRoleAsync(string peer, string role, CancellationToken ct = default) => rpc.CallAsync<P2PPeer>("v1.peer.role", new { peer, role }, ct);

    public Task<P2PPeer?> PeerSetAsync(string peer, string? name = null, bool? autoAccept = null, CancellationToken ct = default) => rpc.CallAsync<P2PPeer>("v1.peer.set", new { peer, name, autoAccept }, ct);

    public Task PeerRemoveAsync(string deviceId, CancellationToken ct = default) => rpc.CallAsync("v1.peers.remove", new { deviceId }, ct);

    /// <param name="mode"><c>invite</c> (a <c>lapis://pair</c> URI usable anywhere) or <c>code</c> (a LAN short code).</param>
    public Task<P2PPairInfo?> PairStartAsync(string mode, int ttlSeconds = 600, CancellationToken ct = default) => rpc.CallAsync<P2PPairInfo>("v1.pair.start", new { mode, ttlSeconds }, ct);

    public Task<P2PPeer?> PairAcceptAsync(string codeOrInvite, string? name = null, CancellationToken ct = default) => rpc.CallAsync<P2PPeer>("v1.pair.accept", new { code = codeOrInvite, name }, ct);

    public Task PairCancelAsync(string sessionId, CancellationToken ct = default) => rpc.CallAsync("v1.pair.cancel", new { sessionId }, ct);

    public async Task<JsonElement> ConfigGetAsync(string path, CancellationToken ct = default) => await rpc.CallAsync("v1.config.get", new { path }, ct);

    public Task ConfigSetAsync(string path, object? value, CancellationToken ct = default) => rpc.CallAsync("v1.config.set", new { path, value }, ct);

    public async Task<IReadOnlyList<P2PTransfer>> TransfersAsync(CancellationToken ct = default) => await rpc.CallAsync<List<P2PTransfer>>("v1.transfer.list", null, ct) ?? [];

    public Task<P2PTransfer?> TransferSendAsync(string peer, string path, CancellationToken ct = default) => rpc.CallAsync<P2PTransfer>("v1.transfer.send", new { peer, path }, ct);

    /// <summary>Pulls <paramref name="share"/> (<c>name</c> or <c>name/path</c>) from <paramref name="peer"/>; <paramref name="autoSources"/> also probes every connected peer for identical content.</summary>
    public Task<P2PTransfer?> TransferPullAsync(string peer, string share, string? directory, IReadOnlyList<string>? sources, bool autoSources, CancellationToken ct = default)
        => rpc.CallAsync<P2PTransfer>("v1.transfer.pull", new { peer, share, directory, sources, autoSources }, ct);

    public Task<P2PTransfer?> TransferSourcesAsync(string id, IReadOnlyList<string>? sources, bool autoSources, CancellationToken ct = default)
        => rpc.CallAsync<P2PTransfer>("v1.transfer.sources", new { id, sources, autoSources }, ct);

    public Task<P2PTransfer?> TransferApproveAsync(string id, string directory, CancellationToken ct = default) => rpc.CallAsync<P2PTransfer>("v1.transfer.approve", new { id, directory }, ct);

    public Task<P2PTransfer?> TransferRejectAsync(string id, CancellationToken ct = default) => rpc.CallAsync<P2PTransfer>("v1.transfer.reject", new { id }, ct);

    public Task<P2PTransfer?> TransferCancelAsync(string id, CancellationToken ct = default) => rpc.CallAsync<P2PTransfer>("v1.transfer.cancel", new { id }, ct);

    public Task ServiceExposeAsync(P2PServiceExpose service, CancellationToken ct = default) => rpc.CallAsync("v1.services.expose", service, ct);

    public Task ServiceUnexposeAsync(string name, CancellationToken ct = default) => rpc.CallAsync("v1.services.unexpose", new { name }, ct);

    public Task<P2PForward?> ServiceConnectAsync(string peer, string service, IReadOnlyList<string> protocols, string? listen, string? mode, CancellationToken ct = default)
        => rpc.CallAsync<P2PForward>("v1.services.connect", new { peer, service, protocols, listen, mode }, ct);

    public Task ServiceDisconnectAsync(string id, CancellationToken ct = default) => rpc.CallAsync("v1.services.disconnect", new { id }, ct);

    public Task ShutdownAsync(CancellationToken ct = default) => rpc.CallAsync("v1.daemon.shutdown", null, ct);
}
