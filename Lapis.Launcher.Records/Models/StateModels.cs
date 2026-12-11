using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Lapis.Launcher.Core.Acquisition;

namespace Lapis.Launcher.Records.Models;

// The launcher's small state tables, moved here from the retired lapis.db with the same names and columns, so
// LapisStore's SQL (text ids, ISO-8601 text times) keeps working unchanged. Mapped for migrations; read and
// written through LapisStore.

[Table("Lapis_KeyValues")]
public class KeyValueEntry
{
    [Key]
    public string Key { get; set; } = "";

    public string Value { get; set; } = "";

    /// <summary>ISO-8601 UTC.</summary>
    public string UpdatedOn { get; set; } = "";
}

[Table("Lapis_PendingUnlocks")]
public class PendingUnlockEntry
{
    public string UserId { get; set; } = "";
    public string GameId { get; set; } = "";
    public string ApiName { get; set; } = "";
    public string UnlockedAt { get; set; } = "";
}

[Table("Lapis_AchievementProgress")]
public class AchievementProgressEntry
{
    public string UserId { get; set; } = "";
    public string GameId { get; set; } = "";
    public string ApiName { get; set; } = "";
    public int CurrentProgress { get; set; }
    public int MaxProgress { get; set; }
    public string UpdatedAt { get; set; } = "";
    public int Pending { get; set; }
}

[Table("Lapis_ServerProfiles")]
public class ServerProfileEntry
{
    [Key]
    public string Id { get; set; } = "";

    public string ServerKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string? UserName { get; set; }
    public string? Token { get; set; }
    public string? ProxyHeaders { get; set; }
    public string CreatedOn { get; set; } = "";
    public string? LastConnectedOn { get; set; }
}

/// <summary>A <see cref="TransferJob"/> as stored.</summary>
[Table("TransferJobs")]
public class TransferJobEntry
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(32)]
    public string Kind { get; set; } = "";

    [MaxLength(16)]
    public string Status { get; set; } = "";

    [MaxLength(160)]
    public string? CatalogKey { get; set; }

    public Guid? GameRecordId { get; set; }

    [MaxLength(512)]
    public string Title { get; set; } = "";

    [MaxLength(16)]
    public string SourceKind { get; set; } = "";

    [MaxLength(128)]
    public string DriverKey { get; set; } = "";

    [MaxLength(256)]
    public string? SourceLabel { get; set; }

    [MaxLength(1024)]
    public string? Destination { get; set; }

    /// <summary>JSON column.</summary>
    public IReadOnlyList<TransferStep> Steps { get; set; } = [];

    public long BytesDone { get; set; }
    public long? BytesTotal { get; set; }
    public double? Progress { get; set; }
    public double? BytesPerSecond { get; set; }

    /// <summary>JSON column: the newest output lines.</summary>
    public IReadOnlyList<string> LogTail { get; set; } = [];

    /// <summary>JSON column.</summary>
    public TransferError? Error { get; set; }

    public string? DriverState { get; set; }

    /// <summary>The transfer made the record, so discarding the job may remove it again.</summary>
    public bool RecordCreated { get; set; }

    /// <summary>A <c>GameState</c> name: the game's resting state when the transfer was queued, put back if it doesn't finish.</summary>
    [MaxLength(16)]
    public string? PreviousState { get; set; }

    public int Attempt { get; set; }

    public DateTime CreatedOn { get; set; }
    public DateTime? StartedOn { get; set; }
    public DateTime? EndedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
}

/// <summary>
/// One state of a game's saves on this computer and where it came from: the local save lineage. Each row names
/// its parent (<see cref="ParentSaveId"/>), so two devices' histories can be compared and a divergence is
/// visible; rows are only ever added.
/// </summary>
[Table("SaveLineage")]
public class SaveLineageRow
{
    [Key]
    public Guid Id { get; set; }

    public Guid GameRecordId { get; set; }

    /// <summary>Who holds the state (<c>local</c>, <c>local-folder</c>, <c>lapis-server</c>...).</summary>
    [MaxLength(64)]
    public string Provider { get; set; } = "";

    /// <summary>The provider's id for the state: the save fingerprint for <c>local</c>.</summary>
    [MaxLength(128)]
    public string SaveId { get; set; } = "";

    [MaxLength(128)]
    public string? ParentSaveId { get; set; }

    [MaxLength(64)]
    public string? DeviceId { get; set; }

    /// <summary>When the save was taken (its newest file's time), UTC.</summary>
    public DateTime SavedOn { get; set; }

    /// <summary>When the row was recorded, UTC.</summary>
    public DateTime RecordedOn { get; set; }

    [MaxLength(256)]
    public string? Note { get; set; }
}
