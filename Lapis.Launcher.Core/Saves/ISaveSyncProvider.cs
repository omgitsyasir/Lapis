namespace Lapis.Launcher.Core.Saves;

/// <summary>
/// A place a game's saves are kept besides the computer it's played on: a folder, a Lapis server, later peers or
/// a cloud drive. Each holds snapshots: whole save archives in the SDK's format, newest wins. A game's
/// <see cref="SaveSyncPolicy"/> names which it uses, in order. Implementations never throw for a missing
/// snapshot; whoever calls them logs anything they do throw and carries on.
/// </summary>
public interface ISaveSyncProvider
{
    /// <summary>Stable key a <see cref="SaveSyncPolicy"/> names, such as <c>local-folder</c>.</summary>
    string Key { get; }

    string DisplayName { get; }

    /// <summary>Whether it can hold <paramref name="target"/>'s saves now (configured, connected, bound).</summary>
    bool IsAvailable(SaveSyncTarget target);

    /// <summary>The newest snapshot it holds for the game, if any.</summary>
    Task<SaveSnapshot?> GetLatestAsync(SaveSyncTarget target, CancellationToken cancellationToken);

    /// <summary>Copies <paramref name="snapshot"/>'s archive to <paramref name="destination"/>. False when it's gone.</summary>
    Task<bool> DownloadAsync(SaveSyncTarget target, SaveSnapshot snapshot, string destination, CancellationToken cancellationToken);

    /// <summary>Stores the archive at <paramref name="archive"/> as a new snapshot taken at <paramref name="savedOn"/>.</summary>
    Task<SaveSnapshot?> UploadAsync(SaveSyncTarget target, string archive, DateTime savedOn, CancellationToken cancellationToken);
}

/// <summary>A game whose saves are being synced.</summary>
/// <param name="RecordId">Its record.</param>
/// <param name="CanonicalId">Its record's canonical id (folder names).</param>
/// <param name="GameId">The id it's launched under: the record's for a game no server holds, else the server game's.</param>
/// <param name="InstallDirectory">Where it's installed (save paths resolve against it).</param>
/// <param name="ManifestDocument">Its install manifest (YAML, the SDK's <c>Manifest.yml</c>), whose save paths are packed.</param>
/// <param name="SavePaths">The manifest's save paths, for display and checks.</param>
/// <param name="ServerGameId">The active server's game it's bound to, if any.</param>
/// <param name="SdkSyncsServer">The SDK already syncs it with the server around this launch.</param>
/// <param name="Policy">The record's policy; null for the default.</param>
public sealed record SaveSyncTarget(
    Guid RecordId,
    string CanonicalId,
    string Title,
    Guid GameId,
    string InstallDirectory,
    string ManifestDocument,
    IReadOnlyList<SavePathSpec> SavePaths,
    Guid? ServerGameId,
    bool SdkSyncsServer,
    SaveSyncPolicy? Policy = null)
{
    /// <summary>A file and folder name for the game: its canonical id with characters file systems refuse replaced.</summary>
    public string FolderName
    {
        get
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(CanonicalId.Select(c => c == ':' || Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
        }
    }
}

/// <param name="Type"><c>File</c> or <c>Registry</c>.</param>
public sealed record SavePathSpec(string Path, string Type = "File", string? WorkingDirectory = null, bool IsRegex = false, string? Platforms = null);

/// <param name="Provider">The <see cref="ISaveSyncProvider.Key"/> holding it.</param>
/// <param name="Id">The provider's id for it (a file name, a server save id).</param>
/// <param name="SavedOn">When the save was taken, UTC.</param>
/// <param name="DeviceId">The device that took it, when known.</param>
public sealed record SaveSnapshot(string Provider, string Id, DateTime SavedOn, string? DeviceId = null, long? Size = null);

/// <summary>Which save sync providers a game uses, by key, in order of preference.</summary>
public sealed record SaveSyncPolicy
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Provider keys (e.g. <c>lapis-server</c>, <c>local-folder</c>); empty for the launcher's default.</summary>
    public IReadOnlyList<string> Providers { get; init; } = [];

    /// <summary>The game's saves don't sync at all.</summary>
    public bool Disabled { get; init; }

    public bool Equals(SaveSyncPolicy? other)
        => other is not null && SchemaVersion == other.SchemaVersion && Disabled == other.Disabled && Providers.SequenceEqual(other.Providers);

    public override int GetHashCode() => HashCode.Combine(SchemaVersion, Disabled, Providers.Count);
}

/// <summary>
/// One save in a game's lineage: which device made it from which parent. Conflicts are copied aside and surfaced,
/// never resolved by deleting.
/// </summary>
public sealed record SaveLineageEntry(string Provider, string SaveId, string? ParentSaveId, string? DeviceId, DateTime SavedOn);
