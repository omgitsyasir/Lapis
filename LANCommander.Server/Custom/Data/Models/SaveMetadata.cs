using LANCommander.Custom.Contracts.Saves;

namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// What Lapis knows about an upstream save beyond its record (Lapis-owned table
/// <c>Lapis_SaveMetadata</c>, one row per <c>GameSaves</c> row, removed with it). Saves without a row,
/// from before Lapis or from stock launchers, read as <see cref="SaveBranchStatus.Active"/> with no device.
/// </summary>
public class SaveMetadata
{
    /// <summary>The upstream save (primary key, foreign key to <c>GameSaves</c>, cascade on delete).</summary>
    public Guid GameSaveId { get; set; }

    /// <summary>The device it was uploaded from (set null when the device is forgotten).</summary>
    public Guid? ClientDeviceId { get; set; }

    public ClientDevice? ClientDevice { get; set; }

    /// <summary>The save it was played from (set null when that save is deleted, e.g. culled by upstream).</summary>
    public Guid? ParentSaveId { get; set; }

    public SaveBranchStatus BranchStatus { get; set; }

    /// <summary>Uploaded as a rollback to <see cref="ParentSaveId"/>.</summary>
    public bool IsRollback { get; set; }

    /// <summary>JSON: the archive's save paths and files (<see cref="LANCommander.Server.Custom.Saves.SaveArchiveIndex"/>); null until read.</summary>
    public string? IndexJson { get; set; }

    public int FileCount { get; set; }

    /// <summary>When the archive was read; null when it hasn't been, or couldn't be.</summary>
    public DateTime? IndexedOn { get; set; }
}
