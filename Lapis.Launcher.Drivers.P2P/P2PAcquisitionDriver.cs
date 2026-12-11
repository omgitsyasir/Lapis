using System.Text.Json;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>What a swarm transfer keeps in <see cref="TransferJob.DriverState"/> so a resume needs nothing else.</summary>
/// <param name="Peer">The peer the pull was started against (its device id).</param>
/// <param name="Share">The share name: <c>t-{tree hash prefix}</c>.</param>
/// <param name="TreeHash">The base layer's tree hash the files must have when they arrive.</param>
/// <param name="ExtraSources">Other peers named by the player; every connected peer with the same share is found anyway.</param>
/// <param name="TransferId">The sidecar's own transfer id once started: a resume attaches to it.</param>
/// <param name="Sources">Each source peer's last known state (<c>active</c>, <c>unavailable</c>, <c>mismatch</c>, <c>refused</c>, <c>failed</c>) and bytes.</param>
public sealed record SwarmJobState(string Peer, string Share, string? TreeHash, IReadOnlyList<string> ExtraSources, string? TransferId = null, IReadOnlyList<SwarmSourceState>? Sources = null);

public sealed record SwarmSourceState(string Peer, string? State, long Bytes, bool Auto, string? Error);

/// <summary>
/// The peer swarm as an acquisition driver: pulls a game's share by multi-source swarming (<c>v1.transfer.pull</c>
/// with <c>autoSources</c>, more peers added with <c>v1.transfer.sources</c>), streams progress and each source's
/// state into the job, checks the arrived files against the expected tree hash, and leaves them in
/// <see cref="TransferJob.Destination"/> for the shared post-acquisition pipeline. Fails soft: every problem is a
/// <see cref="TransferError"/> on the job.
/// </summary>
public sealed class P2PAcquisitionDriver(P2PDaemon daemon, ITreeHasher? hasher = null, ILogger<P2PAcquisitionDriver>? logger = null) : IAcquisitionDriver
{
    public const string DriverKey = "p2p";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Key => DriverKey;

    public string DisplayName => "Peers";

    public GameSourceKind SourceKind => GameSourceKind.Peer;

    /// <summary>How often a running pull is looked at (events make it faster to show, this makes it certain).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a pull may show no progress at all before it fails.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The request that has the manager swarm <paramref name="treeHash"/> from <paramref name="peerId"/>.</summary>
    public static TransferRequest RequestFor(CatalogKey key, string title, string destination, string peerId, string treeHash, string? peerLabel = null, IReadOnlyList<string>? extraSources = null, GameMetadata? metadata = null, Guid? jobId = null)
    {
        var share = P2PNames.ShareFor(treeHash) ?? throw new ArgumentException("Not a tree hash.", nameof(treeHash));

        return new TransferRequest(
            key,
            title,
            DriverKey,
            destination,
            TransferKind.Swarm,
            peerLabel ?? "Peers",
            new GameSource(GameSourceKind.Peer, DriverKey, peerId, share, peerLabel, treeHash),
            metadata,
            DriverState: JsonSerializer.Serialize(new SwarmJobState(peerId, share, treeHash, extraSources ?? []), Json),
            JobId: jobId);
    }

    public static SwarmJobState? StateOf(TransferJob job)
    {
        try
        {
            return job.DriverState == null ? null : JsonSerializer.Deserialize<SwarmJobState>(job.DriverState, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<bool> CanAcquireAsync(GameEntity game, CancellationToken cancellationToken = default)
        => Task.FromResult(daemon.Status == Lapis.Launcher.Core.P2P.P2PStatus.Running
                           && game.Sources.Any(s => s.Kind == GameSourceKind.Peer && P2PNames.ShareFor(s.ManifestHash) != null));

    public async Task<TransferJob> AcquireAsync(TransferJob job, ITransferProgress progress, CancellationToken cancellationToken)
    {
        if (StateOf(job) is not { } state || string.IsNullOrEmpty(job.Destination))
            return Fail(job, "swarm.state", "The transfer has no peer or folder recorded.", retryable: false);

        if (daemon.Client is not { } client)
            return Fail(job, "p2p.unavailable", "Peer sharing isn't running.", retryable: true, action: "Start P2P in Settings, then retry.");

        var staging = job.Destination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".p2p-" + job.Id.ToString("N")[..8];
        P2PTransfer? transfer = null;

        try
        {
            // A resume attaches to the transfer the sidecar already has
            if (state.TransferId != null)
                transfer = (await client.TransfersAsync(cancellationToken)).FirstOrDefault(t => t.Id == state.TransferId && !t.IsFinal);

            if (transfer == null)
            {
                Directory.CreateDirectory(staging);
                transfer = await client.TransferPullAsync(state.Peer, state.Share, staging, state.ExtraSources.Count > 0 ? state.ExtraSources : null, autoSources: true, cancellationToken);

                if (transfer == null)
                    return Fail(job, "swarm.pull", "The sidecar didn't start the transfer.", retryable: true);

                progress.Log($"Pulling {state.Share} from {state.Peer} (multi-source)");
            }

            state = state with { TransferId = transfer.Id };
            job = job with { DriverState = Serialize(state) };
            progress.Report(job);

            return await FollowAsync(client, job, state, transfer.Id, staging, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await TryCancelAsync(client, state.TransferId);
            return job with { Status = TransferStatus.Cancelled };
        }
        catch (P2PRpcException ex)
        {
            logger?.LogWarning(ex, "[P2P] The swarm pull for {Title} failed", job.Title);
            return Fail(job, "swarm.pull", ex.Message, retryable: ex.Code != P2PRpcException.Forbidden, action: ex.Code == P2PRpcException.Forbidden ? "The peer hasn't shared this game with you." : null);
        }
        catch (IOException ex)
        {
            logger?.LogWarning(ex, "[P2P] The sidecar connection was lost during {Title}", job.Title);
            return Fail(job, "p2p.connection", "The connection to the peer service was lost.", retryable: true, action: "Resume once P2P is running again.");
        }
    }

    private async Task<TransferJob> FollowAsync(P2PClient client, TransferJob job, SwarmJobState state, string id, string staging, ITransferProgress progress, CancellationToken ct)
    {
        var lastBytes = 0L;
        var lastAt = DateTime.UtcNow;
        var lastProgress = DateTime.UtcNow;
        var announced = new Dictionary<string, string>(StringComparer.Ordinal);
        double? speed = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var current = (await client.TransfersAsync(ct)).FirstOrDefault(t => t.Id == id);

            if (current == null)
                return Fail(job, "swarm.lost", "The sidecar no longer has this transfer.", retryable: true, action: "Retry to start it again.");

            var now = DateTime.UtcNow;

            if (current.BytesDone != lastBytes)
            {
                speed = (current.BytesDone - lastBytes) / Math.Max((now - lastAt).TotalSeconds, 0.001);
                lastBytes = current.BytesDone;
                lastProgress = now;
            }

            lastAt = now;

            var sources = current.Sources?.Select(s => new SwarmSourceState(s.Peer, s.State, s.Bytes, s.Auto, s.Error)).ToList() ?? [];

            foreach (var source in sources)
                if (source.State != null && announced.GetValueOrDefault(source.Peer) != source.State)
                {
                    announced[source.Peer] = source.State;
                    progress.Log($"Source {Short(source.Peer)}: {source.State}{(source.Error is { Length: > 0 } e ? " (" + e + ")" : "")}");
                }

            state = state with { Sources = sources };

            job = job with
            {
                DriverState = Serialize(state),
                BytesDone = current.BytesDone,
                BytesTotal = current.BytesTotal > 0 ? current.BytesTotal : job.BytesTotal,
                Progress = current.BytesTotal > 0 ? Math.Clamp((double)current.BytesDone / current.BytesTotal, 0, 1) : job.Progress,
                BytesPerSecond = speed,
            };

            switch (current.State)
            {
                case "completed":
                    return await FinishAsync(job, state, staging, progress, ct);

                case "failed" or "rejected":
                    return Fail(job, current.State == "rejected" ? "swarm.rejected" : "swarm.failed", current.Error is { Length: > 0 } err ? err : $"The transfer {current.State}.", retryable: current.State == "failed");

                case "cancelled":
                    return job with { Status = TransferStatus.Cancelled };
            }

            progress.Report(job);

            if (now - lastProgress > StallTimeout)
            {
                await TryCancelAsync(client, id);
                return Fail(job, "swarm.stalled", "No peer sent anything for a while.", retryable: true, action: "Check that a peer with this game is online, then resume.");
            }

            await Task.Delay(PollInterval, ct);
        }
    }

    private async Task<TransferJob> FinishAsync(TransferJob job, SwarmJobState state, string staging, ITransferProgress progress, CancellationToken ct)
    {
        try
        {
            MoveContent(staging, job.Destination!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(job, "swarm.move", $"The files arrived but couldn't be put in {job.Destination}: {ex.Message}", retryable: true, action: "Free the folder, then resume.");
        }

        // Identity is the hash: the folder must be the build the share was named for
        if (hasher != null && state.TreeHash is { Length: > 0 } expected)
        {
            progress.Log("Checking the files against the shared build");
            var summary = await hasher.HashAsync(job.Destination!, false, ct);

            if (!string.Equals(summary.Root, expected, StringComparison.OrdinalIgnoreCase))
                return Fail(job, "swarm.hash", "The files that arrived aren't the build the peers shared (their tree hash differs).", retryable: true, action: "Retry, or pull from a different peer.");
        }

        return job with { Status = TransferStatus.Completed, Progress = 1, BytesPerSecond = null };
    }

    /// <summary>Moves what a pull wrote into <paramref name="staging"/> into <paramref name="destination"/>: the share's own folder when it wrote one, else everything.</summary>
    internal static void MoveContent(string staging, string destination)
    {
        if (!Directory.Exists(staging))
            throw new IOException("Nothing was received.");

        var entries = Directory.GetFileSystemEntries(staging);
        var root = entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : staging;

        Directory.CreateDirectory(destination);

        foreach (var entry in Directory.GetFileSystemEntries(root))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));

            if (Directory.Exists(entry))
            {
                if (Directory.Exists(target))
                    MoveContent(entry, target);
                else
                    Directory.Move(entry, target);
            }
            else
            {
                File.Move(entry, target, overwrite: true);
            }
        }

        Directory.Delete(staging, recursive: true);
    }

    private async Task TryCancelAsync(P2PClient client, string? id)
    {
        if (id == null)
            return;

        try
        {
            await client.TransferCancelAsync(id, new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token);
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[P2P] A transfer couldn't be cancelled");
        }
    }

    private static string Serialize(SwarmJobState state) => JsonSerializer.Serialize(state, Json);

    private static string Short(string peer) => peer.Split('-')[0];

    private static TransferJob Fail(TransferJob job, string code, string message, bool retryable, string? action = null)
        => job with { Status = TransferStatus.Failed, Error = new TransferError(code, message, retryable, action) };
}
