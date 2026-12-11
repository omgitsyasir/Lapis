using Lapis.Launcher.Core.Saves;
using Lapis.SDK.Helpers;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <summary>Reads a <see cref="SaveSyncTarget"/>'s install manifest (kept as YAML so Core stays free of the SDK).</summary>
public static class SaveTargetManifest
{
    public static ManifestGame Read(SaveSyncTarget target)
        => ManifestHelper.Deserialize<ManifestGame>(target.ManifestDocument) ?? new ManifestGame { Id = target.GameId, Title = target.Title };

    public static SaveSyncTarget Create(Records.Models.GameRecord record, System.Guid gameId, string folder, ManifestGame manifest, System.Guid? serverGameId, bool sdkSyncsServer)
        => new(
            record.Id,
            record.CanonicalId,
            record.Title,
            gameId,
            folder,
            ManifestHelper.Serialize(manifest),
            (manifest.SavePaths ?? []).Select(p => new SavePathSpec(p.Path, p.Type.ToString(), p.WorkingDirectory, p.IsRegex, p.Platforms.ToString())).ToList(),
            serverGameId,
            sdkSyncsServer,
            record.SaveSyncPolicy);
}
