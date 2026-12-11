using Lapis.Launcher.Core.Saves;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Lapis.SDK.Helpers;
using Lapis.SDK.Services;
using Lapis.SDK.Utilities;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <param name="Path">The archive, in the SDK's save format.</param>
/// <param name="Fingerprint">What's in it (names, sizes and CRCs of the save files, not the manifest), to tell whether a save changed.</param>
/// <param name="NewestFile">The newest save file's time, UTC, when the archive records one.</param>
public sealed record PackedSave(string Path, int FileCount, string Fingerprint, DateTime? NewestFile);

/// <summary>
/// Packs a game's saves into the SDK's archive format (<c>SavePacker</c>, the manifest's save paths for this
/// platform) and restores one (<c>SaveClient.RestoreAsync</c>), so every <see cref="ISaveSyncProvider"/> stores
/// archives the server, the SDK and each other can read.
/// </summary>
public sealed class SaveArchiveService
{
    private readonly Func<string, string, Guid, Task> _restore;

    public SaveArchiveService(SaveClient saves) : this(saves.RestoreAsync)
    {
    }

    /// <param name="restore">Extracts an archive (path, install directory, game id) over the game's save locations.</param>
    internal SaveArchiveService(Func<string, string, Guid, Task> restore) => _restore = restore;

    /// <summary>Packs <paramref name="target"/>'s saves to <paramref name="destination"/>; null when it has none on disk.</summary>
    public async Task<PackedSave?> PackAsync(SaveSyncTarget target, string destination)
    {
        var savePaths = SaveTargetManifest.Read(target).SavePaths?.Where(p => EnvironmentHelper.SupportsCurrentRuntime(p.Platforms)).ToList() ?? [];

        if (savePaths.Count == 0)
            return null;

        using var packer = new SavePacker(target.InstallDirectory);
        packer.AddPaths(savePaths);

        if (!packer.HasEntries())
            return null;

        await packer.AddManifestAsync(SaveTargetManifest.Read(target));

        var stream = await packer.PackAsync();
        stream.Position = 0;

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(destination))!);

        await using (var file = File.Create(destination))
            await stream.CopyToAsync(file);

        return Describe(destination);
    }

    /// <summary>Extracts <paramref name="archive"/> over <paramref name="target"/>'s save locations.</summary>
    public Task RestoreAsync(SaveSyncTarget target, string archive) => _restore(archive, target.InstallDirectory, target.GameId);

    /// <summary>What an archive holds; null when it isn't a readable zip.</summary>
    public static PackedSave? Describe(string archive)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive);

            var files = zip.Entries
                .Where(e => !e.FullName.EndsWith('/') && !string.Equals(e.FullName, ManifestHelper.ManifestFilename, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.Ordinal)
                .ToList();

            var text = new StringBuilder();

            foreach (var entry in files)
                text.Append(entry.FullName).Append('\t').Append(entry.Length).Append('\t').Append(entry.Crc32.ToString("x8")).Append('\n');

            var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));

            DateTime? newest = files.Count == 0 ? null : files.Max(e => e.LastWriteTime.UtcDateTime);

            // Zip times start in 1980; anything older means the packer recorded none
            if (newest < new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc))
                newest = null;

            return new PackedSave(archive, files.Count, fingerprint, newest);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
