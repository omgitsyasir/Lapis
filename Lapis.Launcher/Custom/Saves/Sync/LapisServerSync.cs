using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lapis.SDK.Helpers;
using Lapis.SDK.Services;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <summary>
/// The active Lapis (or LANCommander) server's cloud saves, through the SDK's <c>SaveClient</c>, for a game bound
/// to one of its games. Available only while connected, and never around a launch the SDK already syncs with the
/// server itself (<see cref="SaveSyncTarget.SdkSyncsServer"/>: upstream's play flow downloads before and uploads
/// after), so a save is never sent twice.
/// </summary>
public sealed class LapisServerSync(SaveClient saves, IConnectionClient connection) : ISaveSyncProvider
{
    public const string ProviderKey = "lapis-server";

    public string Key => ProviderKey;

    public string DisplayName => "Lapis server";

    public bool IsAvailable(SaveSyncTarget target)
        => target.ServerGameId != null && !target.SdkSyncsServer && connection.IsConnected() && !connection.IsOfflineMode();

    public async Task<SaveSnapshot?> GetLatestAsync(SaveSyncTarget target, CancellationToken cancellationToken)
    {
        if (target.ServerGameId is not { } gameId)
            return null;

        var latest = await saves.GetLatestAsync(gameId);

        return latest == null || latest.Id == Guid.Empty
            ? null
            : new SaveSnapshot(ProviderKey, latest.Id.ToString("D"), DateTime.SpecifyKind(latest.CreatedOn, DateTimeKind.Utc), Size: latest.Size);
    }

    public async Task<bool> DownloadAsync(SaveSyncTarget target, SaveSnapshot snapshot, string destination, CancellationToken cancellationToken)
    {
        if (target.ServerGameId is not { } gameId)
            return false;

        var downloaded = await saves.DownloadLatestAsync(gameId, _ => { }, () => { });

        if (downloaded is not { Exists: true })
            return false;

        File.Move(downloaded.FullName, destination, overwrite: true);
        return true;
    }

    public async Task<SaveSnapshot?> UploadAsync(SaveSyncTarget target, string archive, DateTime savedOn, CancellationToken cancellationToken)
    {
        if (target.ServerGameId is not { } gameId)
            return null;

        // The upload route takes the game id from the manifest: the server's game, not the record
        var manifest = ManifestHelper.Deserialize<ManifestGame>(ManifestHelper.Serialize(target.Manifest));
        manifest.Id = gameId;

        await using var stream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);

        var save = await saves.UploadAsync(stream, manifest);

        return save == null ? null : new SaveSnapshot(ProviderKey, save.Id.ToString("D"), savedOn, Size: save.Size);
    }
}
