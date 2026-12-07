using LANCommander.SDK;
using LANCommander.SDK.Enums;
using LANCommander.Server.Services;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>
/// Keeps achievement icons as files in the server's default media storage location, under
/// <c>Lapis/Achievements</c>, apart from upstream's <c>Media</c> records so they never show up as a
/// game's media.
/// </summary>
public sealed class AchievementIconStore(StorageLocationService storageLocations)
{
    public const long MaxIconBytes = 2 * 1024 * 1024;

    /// <summary>Writes an icon, returning its file id and storage location.</summary>
    public async Task<(Guid FileId, Guid StorageLocationId)> SaveAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var location = await storageLocations.DefaultAsync(StorageLocationType.Media)
            ?? throw new InvalidOperationException("The server has no default media storage location.");

        var fileId = Guid.NewGuid();
        var path = PathOf(location.Path, fileId);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, cancellationToken);

        return (fileId, location.Id);
    }

    /// <summary>The icon file's path, or null if it's gone.</summary>
    public async Task<string?> FindAsync(Guid fileId, Guid storageLocationId)
    {
        var location = await storageLocations.GetAsync(storageLocationId);

        if (location == null)
            return null;

        var path = PathOf(location.Path, fileId);

        return File.Exists(path) ? path : null;
    }

    public async Task DeleteAsync(Guid? fileId, Guid? storageLocationId)
    {
        if (fileId is not { } id || storageLocationId is not { } locationId)
            return;

        if (await FindAsync(id, locationId) is { } path)
            File.Delete(path);
    }

    static string PathOf(string storageLocationPath, Guid fileId) =>
        AppPaths.ResolveStorageLocationPath(storageLocationPath, "Lapis", "Achievements", fileId.ToString());

    /// <summary>The MIME type of an image, from its first bytes; JPEG when unknown (Steam's icons).</summary>
    public static string SniffMimeType(ReadOnlySpan<byte> content) => content switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0x47, 0x49, 0x46, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => "image/jpeg",
    };
}
