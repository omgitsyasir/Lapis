namespace LANCommander.Custom.Contracts.Saves;

/// <summary>Headers Lapis adds to upstream's save transfers (<c>/api/Saves/...</c>).</summary>
public static class LapisSaveHeaders
{
    /// <summary>
    /// Request header on an upload: the cloud save the uploaded files were based on (the one last
    /// restored or uploaded on this device). Recorded as the new save's parent.
    /// </summary>
    public const string ParentSaveId = "X-Lapis-Parent-Save-Id";

    /// <summary>
    /// Request header on an upload, <c>1</c> when it is a rollback: the user restored
    /// <see cref="ParentSaveId"/> on purpose, so every newer save of the game still active is marked
    /// <see cref="SaveBranchStatus.Debranched"/>.
    /// </summary>
    public const string Rollback = "X-Lapis-Save-Rollback";

    /// <summary>
    /// Response header on an upload and on a latest-save download: the id of the save stored or sent,
    /// so the launcher knows which cloud save is now on the device.
    /// </summary>
    public const string SaveId = "X-Lapis-Save-Id";
}

/// <summary>Whether a save is on the game's current line of play.</summary>
public enum SaveBranchStatus
{
    Active = 0,

    /// <summary>Skipped by a rollback to an older save: kept, but no longer the line being played.</summary>
    Debranched = 1,
}

/// <summary>A game's cloud saves for the calling user, newest first.</summary>
public sealed class GameSavesResponse
{
    public Guid GameId { get; set; }

    public List<CloudSaveInfo> Saves { get; set; } = [];
}

/// <summary>One cloud save with what Lapis knows about it beyond upstream's record.</summary>
public sealed class CloudSaveInfo
{
    public Guid Id { get; set; }

    public Guid GameId { get; set; }

    public DateTime CreatedOn { get; set; }

    public long Size { get; set; }

    /// <summary>Upstream's <c>RuntimePlatform</c> flags by name, e.g. <c>Windows</c>.</summary>
    public string? Platforms { get; set; }

    /// <summary>The newest save, the one a launcher restores before a launch.</summary>
    public bool IsLatest { get; set; }

    /// <summary>The save this one was played from; null when unknown or since deleted.</summary>
    public Guid? ParentSaveId { get; set; }

    public SaveBranchStatus BranchStatus { get; set; }

    /// <summary>It was uploaded as a rollback to <see cref="ParentSaveId"/>.</summary>
    public bool IsRollback { get; set; }

    /// <summary>The device it was uploaded from; null for saves from before Lapis or from stock launchers.</summary>
    public Guid? DeviceId { get; set; }

    public string? DeviceName { get; set; }

    public string? DeviceOs { get; set; }

    /// <summary>The save paths the archive holds, from its manifest. Files are listed only by the contents route.</summary>
    public List<SavePathContents> Paths { get; set; } = [];

    /// <summary>Registry exports in the archive (<c>_registry0.reg</c>, ...).</summary>
    public List<string> RegistryFiles { get; set; } = [];

    public int FileCount { get; set; }

    /// <summary>False when the archive couldn't be read (missing file, not a zip).</summary>
    public bool Indexed { get; set; }
}

/// <summary>A save path in a save archive and the files stored for it.</summary>
public sealed class SavePathContents
{
    public Guid Id { get; set; }

    /// <summary><c>File</c> or <c>Registry</c>.</summary>
    public string Type { get; set; } = "File";

    /// <summary>As the game's manifest gives it, unexpanded (<c>%APPDATA%\Game</c>, <c>{InstallDir}\saves</c>).</summary>
    public string Path { get; set; } = "";

    public string? WorkingDirectory { get; set; }

    public bool IsRegex { get; set; }

    public string? Platforms { get; set; }

    public int FileCount { get; set; }

    /// <summary>Relative to the save path; filled by the contents route only.</summary>
    public List<SaveFileInfo> Files { get; set; } = [];

    /// <summary>More files exist than were listed.</summary>
    public bool Truncated { get; set; }
}

public sealed class SaveFileInfo
{
    public string Path { get; set; } = "";

    public long Size { get; set; }

    public DateTime? LastModified { get; set; }
}

/// <summary>The calling user's play sessions of a game, newest first, with the device each was played on.</summary>
public sealed class GamePlaySessionsResponse
{
    public Guid GameId { get; set; }

    public List<PlaySessionInfo> Sessions { get; set; } = [];
}

public sealed class PlaySessionInfo
{
    public Guid Id { get; set; }

    public DateTime? Start { get; set; }

    public DateTime? End { get; set; }

    public Guid? DeviceId { get; set; }

    public string? DeviceName { get; set; }
}
