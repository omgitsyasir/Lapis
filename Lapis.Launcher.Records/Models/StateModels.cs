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

    public DateTime CreatedOn { get; set; }
    public DateTime? StartedOn { get; set; }
    public DateTime? EndedOn { get; set; }
    public DateTime UpdatedOn { get; set; }
}
