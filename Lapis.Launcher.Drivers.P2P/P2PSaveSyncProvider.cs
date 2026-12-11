using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

public sealed record P2PSaveSyncOptions
{
    /// <summary>Where this device's snapshots (<c>outbox/</c>), peers' pulled ones (<c>inbox/</c>), the last synced ids (<c>heads/</c>) and set-aside copies (<c>conflicts/</c>) live.</summary>
    public string Root { get; init; } = "";

    /// <summary>This device's id (the launcher's device id): snapshots say who made them.</summary>
    public string DeviceId { get; init; } = "";

    /// <summary>The newest own snapshots kept per game; older ones are pruned from the outbox only.</summary>
    public int KeepCopies { get; init; } = 20;

    /// <summary>How long a pull from one peer may take.</summary>
    public TimeSpan PullTimeout { get; init; } = TimeSpan.FromSeconds(45);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// Peer save sync as an <see cref="ISaveSyncProvider"/> (<c>p2p</c>), over primitives <c>lapis-p2p</c> has: each
/// device keeps a game's save snapshots as whole archives in an outbox folder it shares (named from the game) with
/// its own devices only (<c>full</c> and <c>admin</c> peers, never friends); looking for the latest pulls each
/// such peer's folder (delta sync makes it cheap) and picks the newest across all. Snapshot names carry the
/// lineage (<see cref="SaveLineageGraph"/>: device and parent), so two devices that saved from the same parent are
/// seen as diverged: every diverged head is copied to <c>conflicts/</c> (never overwritten or deleted) and the
/// newest is offered. Snapshots are append-only; only this device's own old ones are pruned.
/// </summary>
public sealed class P2PSaveSyncProvider : ISaveSyncProvider, IDisposable
{
    public const string ProviderKey = "p2p";

    private readonly P2PDaemon _daemon;
    private readonly P2PService _service;
    private readonly P2PSaveSyncOptions _options;
    private readonly ISaveLineageStore? _lineage;
    private readonly ILogger<P2PSaveSyncProvider>? _logger;
    private volatile IReadOnlyList<PeerInfo> _trusted = [];

    public P2PSaveSyncProvider(P2PDaemon daemon, P2PService service, P2PSaveSyncOptions options, ISaveLineageStore? lineage = null, ILogger<P2PSaveSyncProvider>? logger = null)
    {
        _daemon = daemon;
        _service = service;
        _options = options;
        _lineage = lineage;
        _logger = logger;
        service.PeersChanged += OnPeersChanged;
        service.StatusChanged += OnPeersChanged;
        _ = RefreshPeersAsync();
    }

    public string Key => ProviderKey;

    public string DisplayName => "Your other devices";

    private void OnPeersChanged(object? sender, EventArgs e) => _ = RefreshPeersAsync();

    private async Task RefreshPeersAsync()
    {
        try
        {
            _trusted = (await _service.ListPeersAsync()).Where(p => p.Role is PeerRole.Full or PeerRole.Admin).ToList();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "[P2P] Peers couldn't be refreshed for save sync");
        }
    }

    /// <summary>Awaits the peers' refresh (tests and startup).</summary>
    internal Task RefreshAsync() => RefreshPeersAsync();

    public bool IsAvailable(SaveSyncTarget target) => _daemon.Status == P2PStatus.Running && !string.IsNullOrEmpty(_options.Root) && _trusted.Count > 0;

    private string Outbox(SaveSyncTarget t) => Path.Combine(_options.Root, "outbox", t.FolderName);

    private string Inbox(SaveSyncTarget t, string peer) => Path.Combine(_options.Root, "inbox", Safe(peer), t.FolderName);

    private string HeadFile(SaveSyncTarget t) => Path.Combine(_options.Root, "heads", t.FolderName + ".txt");

    private string Conflicts(SaveSyncTarget t) => Path.Combine(_options.Root, "conflicts", t.FolderName);

    private static string Safe(string s) => new(s.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    public async Task<SaveSnapshot?> GetLatestAsync(SaveSyncTarget target, CancellationToken cancellationToken)
    {
        if (!IsAvailable(target))
            return null;

        await PullFromPeersAsync(target, cancellationToken);

        var snapshots = Snapshots(target);

        if (snapshots.Count == 0)
            return null;

        var graph = new SaveLineageGraph(snapshots.Select(s => s.Node));
        var head = ReadHead(target);
        var heads = graph.Heads();
        var newest = snapshots.OrderByDescending(s => s.Node.SavedOn).First();

        // Two devices saved from one parent: keep every diverged head, never overwrite one with another
        var diverged = heads.Where(h => graph.Relate(head, h.Id) == SnapshotRelation.Diverged || (head == null && heads.Count > 1 && h.Id != newest.Node.Id)).ToList();

        foreach (var node in diverged)
            if (snapshots.FirstOrDefault(s => s.Node.Id == node.Id) is { } copy && node.Id != newest.Node.Id)
                PreserveConflict(target, copy.Path);

        if (head != null && graph.Relate(head, newest.Node.Id) == SnapshotRelation.Behind)
            return null;

        return new SaveSnapshot(ProviderKey, newest.Node.Id, newest.Node.SavedOn, newest.Node.DeviceId, new FileInfo(newest.Path).Length);
    }

    public Task<bool> DownloadAsync(SaveSyncTarget target, SaveSnapshot snapshot, string destination, CancellationToken cancellationToken)
    {
        var file = Snapshots(target).FirstOrDefault(s => s.Node.Id == snapshot.Id);

        if (file == null)
            return Task.FromResult(false);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        File.Copy(file.Path, destination, overwrite: true);

        // This device now has that save: the next one made here descends from it
        WriteHead(target, snapshot.Id);
        return Task.FromResult(true);
    }

    public async Task<SaveSnapshot?> UploadAsync(SaveSyncTarget target, string archive, DateTime savedOn, CancellationToken cancellationToken)
    {
        if (!IsAvailable(target) || !File.Exists(archive))
            return null;

        var parent = ReadHead(target);
        var device = string.IsNullOrEmpty(_options.DeviceId) ? "device" : _options.DeviceId;
        var name = SaveLineageGraph.FileName(savedOn, device, parent);
        var node = SaveLineageGraph.ParseFileName(name)!;
        var outbox = Outbox(target);

        Directory.CreateDirectory(outbox);
        var temp = Path.Combine(outbox, name + ".part");
        File.Copy(archive, temp, overwrite: true);
        File.Move(temp, Path.Combine(outbox, name), overwrite: true);

        PruneOutbox(outbox);
        WriteHead(target, node.Id);

        if (_lineage != null)
            try
            {
                await _lineage.AppendAsync(target.RecordId, new SaveLineageEntry(ProviderKey, node.Id, parent, device, node.SavedOn), "synced to your devices", cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "[P2P] The save lineage couldn't be recorded");
            }

        // Peers (own devices only) may pull the folder
        await _service.UpsertShareAsync(new P2PShareConfig(P2PNames.SaveShare(target.CanonicalId), outbox, _trusted.Select(p => p.PeerId).ToList()), cancellationToken);

        return new SaveSnapshot(ProviderKey, node.Id, node.SavedOn, device, new FileInfo(Path.Combine(outbox, name)).Length);
    }

    // ----- Pulling -----

    private async Task PullFromPeersAsync(SaveSyncTarget target, CancellationToken ct)
    {
        if (_daemon.Client is not { } client)
            return;

        foreach (var peer in _trusted.Where(p => p.Online))
        {
            try
            {
                await PullOneAsync(client, target, peer.PeerId, ct);
            }
            catch (Exception ex) when (ex is IOException or P2PRpcException or TimeoutException or UnauthorizedAccessException)
            {
                _logger?.LogDebug(ex, "[P2P] {Peer} couldn't be pulled for saves", peer.PeerId);
            }
        }
    }

    private async Task PullOneAsync(P2PClient client, SaveSyncTarget target, string peer, CancellationToken ct)
    {
        var inbox = Inbox(target, peer);
        var staging = inbox + ".pull";

        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);

        Directory.CreateDirectory(staging);

        var started = await client.TransferPullAsync(peer, P2PNames.SaveShare(target.CanonicalId), staging, null, autoSources: false, ct);

        if (started == null)
            return;

        var deadline = DateTime.UtcNow + _options.PullTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var now = (await client.TransfersAsync(ct)).FirstOrDefault(t => t.Id == started.Id);

            if (now == null || now.State is "failed" or "cancelled" or "rejected")
            {
                // The peer has nothing for this game (or refused): nothing to add
                SafeDelete(staging);
                return;
            }

            if (now.State == "completed")
            {
                Directory.CreateDirectory(inbox);
                P2PAcquisitionDriver.MoveContent(staging, inbox);
                return;
            }

            await Task.Delay(_options.PollInterval, ct);
        }

        try
        {
            await client.TransferCancelAsync(started.Id, ct);
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            // Left to the sidecar's own cleanup
        }

        SafeDelete(staging);
        throw new TimeoutException($"{peer} took too long.");
    }

    // ----- Local files -----

    private sealed record SnapshotFile(LineageNode Node, string Path);

    private List<SnapshotFile> Snapshots(SaveSyncTarget target)
    {
        var folders = new List<string> { Outbox(target) };
        var inboxRoot = Path.Combine(_options.Root, "inbox");

        if (Directory.Exists(inboxRoot))
            folders.AddRange(Directory.EnumerateDirectories(inboxRoot).Select(d => Path.Combine(d, target.FolderName)));

        return folders
            .Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, "*.zip"))
            .Select(f => (Node: SaveLineageGraph.ParseFileName(Path.GetFileName(f)), Path: f))
            .Where(x => x.Node != null)
            .GroupBy(x => x.Node!.Id, StringComparer.Ordinal)
            .Select(g => new SnapshotFile(g.First().Node!, g.First().Path))
            .ToList();
    }

    private void PruneOutbox(string outbox)
    {
        var own = Directory.EnumerateFiles(outbox, "*.zip")
            .Select(f => (Node: SaveLineageGraph.ParseFileName(Path.GetFileName(f)), Path: f))
            .Where(x => x.Node != null)
            .OrderByDescending(x => x.Node!.SavedOn)
            .Skip(Math.Max(_options.KeepCopies, 1));

        foreach (var old in own)
            SafeDelete(old.Path);
    }

    private string? ReadHead(SaveSyncTarget target)
    {
        try
        {
            var file = HeadFile(target);
            return File.Exists(file) ? File.ReadAllText(file).Trim() is { Length: > 0 } id ? id : null : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void WriteHead(SaveSyncTarget target, string id)
    {
        var file = HeadFile(target);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, id);
    }

    /// <summary>Copies a diverged snapshot aside under its own name (numbered when that exists); never replaces one.</summary>
    private void PreserveConflict(SaveSyncTarget target, string file)
    {
        var folder = Conflicts(target);
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(file);
        var destination = Path.Combine(folder, name + ".zip");

        if (File.Exists(destination))
            return;

        File.Copy(file, destination);
        _logger?.LogInformation("[P2P] Two of your devices saved {Game} from the same save; the other copy was kept in {Folder}", target.Title, folder);
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            else if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort
        }
    }

    public void Dispose()
    {
        _service.PeersChanged -= OnPeersChanged;
        _service.StatusChanged -= OnPeersChanged;
    }
}
