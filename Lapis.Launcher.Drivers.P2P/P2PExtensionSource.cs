using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>
/// Extensions offered by paired peers: each peer that shares <see cref="ShareName"/> (a folder in
/// <see cref="ExtensionFolderLayout"/>) has it pulled into a local cache and its manifests listed. Origin is
/// <see cref="ExtensionOrigin.Peer"/>: data-only packages install after their hashes check out, executable ones
/// never without the player's approval of that version (<see cref="ExtensionManager"/>).
/// </summary>
public sealed class P2PExtensionSource(P2PDaemon daemon, P2PService service, string cacheRoot, ILogger<P2PExtensionSource>? logger = null) : IExtensionSource
{
    public const string ShareName = "lapis-extensions";

    public string Key => "p2p-extensions";

    public string DisplayName => "Paired peers";

    public ExtensionOrigin Origin => ExtensionOrigin.Peer;

    public TimeSpan PullTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    private string PeerFolder(string peer) => Path.Combine(cacheRoot, new string(peer.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()));

    public async Task<IReadOnlyList<ExtensionManifest>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (daemon.Client is not { } client)
            return [];

        foreach (var peer in (await service.ListPeersAsync(cancellationToken)).Where(p => p.Online))
            try
            {
                await PullAsync(client, peer.PeerId, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or P2PRpcException or TimeoutException or UnauthorizedAccessException)
            {
                logger?.LogDebug(ex, "[P2P] {Peer}'s extensions couldn't be pulled", peer.PeerId);
            }

        return Directory.Exists(cacheRoot)
            ? Directory.EnumerateDirectories(cacheRoot).SelectMany(ExtensionFolderLayout.ReadManifests).ToList()
            : [];
    }

    public Task<bool> DownloadAsync(ExtensionManifest manifest, string destination, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(cacheRoot))
            return Task.FromResult(false);

        foreach (var folder in Directory.EnumerateDirectories(cacheRoot))
            if (ExtensionFolderLayout.ReadManifests(folder).Any(m => m.Id == manifest.Id && m.Version == manifest.Version))
                return Task.FromResult(ExtensionFolderLayout.CopyFiles(folder, manifest, destination));

        return Task.FromResult(false);
    }

    private async Task PullAsync(P2PClient client, string peer, CancellationToken ct)
    {
        var target = PeerFolder(peer);
        var staging = target + ".pull";

        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);

        Directory.CreateDirectory(staging);
        var started = await client.TransferPullAsync(peer, ShareName, staging, null, autoSources: false, ct);

        if (started == null)
            return;

        var deadline = DateTime.UtcNow + PullTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var now = (await client.TransfersAsync(ct)).FirstOrDefault(t => t.Id == started.Id);

            if (now == null || now.State is "failed" or "cancelled" or "rejected")
            {
                Directory.Delete(staging, recursive: true);
                return;
            }

            if (now.State == "completed")
            {
                Directory.CreateDirectory(target);
                P2PAcquisitionDriver.MoveContent(staging, target);
                return;
            }

            await Task.Delay(PollInterval, ct);
        }

        throw new TimeoutException($"{peer} took too long.");
    }
}
