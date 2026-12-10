using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Records.Models;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <summary>
/// A place a game's saves are kept besides the computer it's played on: a folder (<see cref="LocalFolderSync"/>),
/// a Lapis server (<see cref="LapisServerSync"/>), later S3 or a drive. Each holds snapshots: whole save archives
/// in the SDK's format (what <c>SaveClient.RestoreAsync</c> reads), newest wins. Registered in DI; a record's
/// <see cref="SaveSyncPolicy"/> names which it uses, in order. Implementations never throw for a missing
/// snapshot; the coordinator logs anything they do throw and carries on.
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
/// <param name="Record">Its record.</param>
/// <param name="GameId">The id it's launched under: the record's for a record-only game, else the server game's.</param>
/// <param name="InstallDirectory">Where it's installed (save paths resolve against it).</param>
/// <param name="Manifest">Its install manifest, whose save paths are packed.</param>
/// <param name="ServerGameId">The active server's game it's bound to, if any.</param>
/// <param name="SdkSyncsServer">The SDK already syncs it with the server around this launch (upstream's play flow).</param>
public sealed record SaveSyncTarget(
    GameRecord Record,
    Guid GameId,
    string InstallDirectory,
    ManifestGame Manifest,
    Guid? ServerGameId,
    bool SdkSyncsServer)
{
    /// <summary>A file and folder name for the game: its canonical id with characters file systems refuse replaced.</summary>
    public string FolderName
    {
        get
        {
            var name = Record.CanonicalId;
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var chars = name.Select(c => c == ':' || Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
            return new string(chars);
        }
    }
}

/// <param name="Provider">The <see cref="ISaveSyncProvider.Key"/> holding it.</param>
/// <param name="Id">The provider's id for it (a file name, a server save id).</param>
/// <param name="SavedOn">When the save was taken, UTC.</param>
/// <param name="DeviceId">The device that took it, when known.</param>
public sealed record SaveSnapshot(string Provider, string Id, DateTime SavedOn, string? DeviceId = null, long? Size = null);
