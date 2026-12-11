using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Acquisition;

public enum TransferStatus
{
    Queued,
    Running,
    Paused,
    Completed,
    Failed,
    Cancelled,

    /// <summary>The launcher stopped while it ran; it can be resumed or discarded, never silently lost.</summary>
    Interrupted,
}

public enum TransferKind
{
    /// <summary>A server download (archives, then install scripts).</summary>
    ServerDownload,

    /// <summary>An external depot/acquisition tool's run.</summary>
    ToolRun,

    /// <summary>A multi-source peer swarm.</summary>
    Swarm,

    /// <summary>Packaging a game (the packaging wizard's worker).</summary>
    Packaging,
}

/// <summary>One step of a job, such as <c>1/2 Downloading</c>, <c>2/2 Configuring</c>.</summary>
public sealed record TransferStep(string Name, TransferStatus Status, double? Progress = null);

/// <param name="Code">Stable, machine-readable (<c>tool.exit</c>, <c>disk.full</c>, <c>folder.empty</c>...).</param>
/// <param name="Retryable">Whether Retry can work as things are.</param>
/// <param name="Action">What the player can do about it, as a short phrase.</param>
public sealed record TransferError(string Code, string Message, bool Retryable = true, string? Action = null);

/// <summary>
/// A transfer of a game's files to this computer, persisted in records.db so a crash or restart shows it as
/// interrupted with Resume/Discard. Record first: a job exists (with its record) before its first byte moves.
/// </summary>
public sealed record TransferJob
{
    public Guid Id { get; init; }
    public TransferKind Kind { get; init; }
    public TransferStatus Status { get; init; } = TransferStatus.Queued;

    public CatalogKey CatalogKey { get; init; }

    /// <summary>The record it fills, once bound.</summary>
    public Guid? RecordId { get; init; }

    public string Title { get; init; } = "";

    public GameSourceKind SourceKind { get; init; }
    public string DriverKey { get; init; } = "";

    /// <summary>Shown as the card's source badge (a tool's name, a server's name).</summary>
    public string? SourceLabel { get; init; }

    /// <summary>Where the files go.</summary>
    public string? Destination { get; init; }

    public IReadOnlyList<TransferStep> Steps { get; init; } = [];

    public long BytesDone { get; init; }
    public long? BytesTotal { get; init; }

    /// <summary>0..1 when known.</summary>
    public double? Progress { get; init; }

    public double? BytesPerSecond { get; init; }

    /// <summary>The newest lines of output, oldest first.</summary>
    public IReadOnlyList<string> LogTail { get; init; } = [];

    public TransferError? Error { get; init; }

    /// <summary>Driver-specific detail as JSON (a tool's command line, a swarm's sources), opaque to Core.</summary>
    public string? DriverState { get; init; }

    public DateTime CreatedOn { get; init; }
    public DateTime? StartedOn { get; init; }
    public DateTime? EndedOn { get; init; }
    public DateTime UpdatedOn { get; init; }

    public bool IsActive => Status is TransferStatus.Queued or TransferStatus.Running or TransferStatus.Paused;

    public TimeSpan? EstimatedRemaining
        => BytesTotal is long total && BytesPerSecond is > 0 && total > BytesDone
            ? TimeSpan.FromSeconds((total - BytesDone) / BytesPerSecond.Value)
            : null;

    /// <summary>What a job still marked active becomes when the launcher starts again.</summary>
    public TransferJob AfterRestart(DateTime now)
        => IsActive ? this with { Status = TransferStatus.Interrupted, EndedOn = EndedOn ?? now, UpdatedOn = now } : this;
}

/// <summary>Keeps transfer jobs (records.db).</summary>
public interface ITransferJobStore
{
    /// <summary>
    /// Makes the stored jobs of <paramref name="kind"/> exactly <paramref name="jobs"/> (added, updated, the rest
    /// removed), in one write: for a driver that keeps its whole list, such as external tool runs.
    /// </summary>
    Task ReplaceAsync(TransferKind kind, IReadOnlyList<TransferJob> jobs, CancellationToken cancellationToken = default);

    /// <summary>The stored jobs of <paramref name="kind"/>, newest first.</summary>
    Task<IReadOnlyList<TransferJob>> ListAsync(TransferKind kind, int max = 50, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferJob>> ListAsync(int max = 50, CancellationToken cancellationToken = default);

    Task<TransferJob?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Inserts or replaces the job.</summary>
    Task SaveAsync(TransferJob job, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Keeps the newest <paramref name="keep"/> finished jobs (active ones always stay).</summary>
    Task<int> PruneAsync(int keep, CancellationToken cancellationToken = default);

    /// <summary>Marks every job still active as <see cref="TransferStatus.Interrupted"/>; returns how many.</summary>
    Task<int> MarkInterruptedAsync(CancellationToken cancellationToken = default);
}
