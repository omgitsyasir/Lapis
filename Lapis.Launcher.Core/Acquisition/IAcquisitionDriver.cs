using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Acquisition;

/// <summary>
/// Something that can put a game's files on this computer: a Lapis server, a depot tool, a peer swarm. The
/// transfer manager creates the record and the job first, then hands the job to the driver; the driver reports
/// progress through <see cref="ITransferProgress"/> and fails soft (an error on the job, never an exception into
/// a view or a launch).
/// </summary>
public interface IAcquisitionDriver
{
    /// <summary>Stable key (<c>lapis-server</c>, <c>depot.{toolId}</c>, <c>p2p</c>).</summary>
    string Key { get; }

    string DisplayName { get; }

    GameSourceKind SourceKind { get; }

    /// <summary>Whether it can deliver <paramref name="game"/> now (connected, tool installed, a peer has it).</summary>
    Task<bool> CanAcquireAsync(GameEntity game, CancellationToken cancellationToken = default);

    /// <summary>
    /// Transfers the job's files into <see cref="TransferJob.Destination"/>. Returns the finished job (completed
    /// or failed with <see cref="TransferJob.Error"/>); cancellation leaves it <see cref="TransferStatus.Cancelled"/>.
    /// </summary>
    Task<TransferJob> AcquireAsync(TransferJob job, ITransferProgress progress, CancellationToken cancellationToken);
}

/// <summary>Where a driver reports a running job; each report is persisted (throttled) and shown.</summary>
public interface ITransferProgress
{
    void Report(TransferJob job);

    void Log(string line);
}
