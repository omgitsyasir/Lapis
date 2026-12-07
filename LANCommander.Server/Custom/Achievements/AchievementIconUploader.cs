using System.IO.Compression;
using LANCommander.Server.Custom.Data;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>One uploaded file: a zip of icons or a single image.</summary>
public sealed record UploadedIconFile(string FileName, byte[] Content);

/// <summary>
/// Adds icon images to a game's existing achievements, apart from the schema import: a zip (Goldberg's
/// <c>achievement_images/</c> or flat images) or individual image files. A file matches an achievement when
/// its name, without extension and ignoring case, is
/// <list type="bullet">
/// <item>the file name of the achievement's icon reference (Steam's hash, or the path in achievements.json), or</item>
/// <item><c>{ApiName}</c> for the unlocked icon, <c>{ApiName}_gray</c> (or <c>_grey</c>, <c>_locked</c>) for the locked one.</item>
/// </list>
/// </summary>
public sealed class AchievementIconUploader(LapisDatabase database, AchievementIconStore icons, ILogger<AchievementIconUploader> logger)
{
    public const string Source = "Icon upload";

    static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp"];
    static readonly string[] GraySuffixes = ["_gray", "_grey", "_locked", "-gray", "-grey", "-locked"];

    public static bool IsImage(string fileName) =>
        ImageExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

    public async Task<AchievementImportResult> UploadAsync(Guid gameId, IReadOnlyList<UploadedIconFile> files, CancellationToken cancellationToken = default)
    {
        var result = new AchievementImportResult { Source = Source };
        var images = new List<(string Name, byte[] Content)>();

        foreach (var file in files)
        {
            if (file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                images.AddRange(await ReadZipAsync(file, result, cancellationToken));
            else if (IsImage(file.FileName))
                images.Add((Path.GetFileName(file.FileName), file.Content));
            else
                result.Warnings.Add($"Skipped {file.FileName}: not a zip or an image.");
        }

        if (images.Count == 0)
            throw new AchievementImportException("No images were found in the upload.");

        await using var context = await database.CreateAsync(cancellationToken);

        var achievements = await context.GameAchievements
            .Where(a => a.GameId == gameId)
            .ToListAsync(cancellationToken);

        if (achievements.Count == 0)
            throw new AchievementImportException("The game has no achievements yet. Import the schema first, then upload its icons.");

        // Name (no extension, any case) -> (achievement, gray?)
        var targets = new Dictionary<string, (Data.Models.GameAchievement Achievement, bool Gray)>(StringComparer.OrdinalIgnoreCase);

        // References from the schema win over API names when both match
        foreach (var a in achievements)
        {
            targets.TryAdd(a.ApiName, (a, false));

            foreach (var suffix in GraySuffixes)
                targets.TryAdd(a.ApiName + suffix, (a, true));
        }

        foreach (var a in achievements)
        {
            if (StemOf(a.IconSourceUrl) is { } icon)
                targets[icon] = (a, false);

            if (StemOf(a.IconGraySourceUrl) is { } gray && !string.Equals(gray, StemOf(a.IconSourceUrl), StringComparison.OrdinalIgnoreCase))
                targets[gray] = (a, true);
        }

        var replaced = new List<(Guid? FileId, Guid? LocationId)>();
        var touched = new HashSet<Guid>();
        var unmatched = new List<string>();
        var now = DateTime.UtcNow;

        foreach (var (name, content) in images)
        {
            if (content.Length == 0 || content.Length > AchievementIconStore.MaxIconBytes)
            {
                result.Warnings.Add($"Skipped {name}: {(content.Length == 0 ? "empty" : "larger than 2 MB")}.");
                continue;
            }

            if (!targets.TryGetValue(Path.GetFileNameWithoutExtension(name), out var target))
            {
                unmatched.Add(name);
                continue;
            }

            var (achievement, gray) = target;
            var (fileId, locationId) = await icons.SaveAsync(content, cancellationToken);

            // Both icons of an achievement share one storage location; if the default location changed since
            // the other icon was saved, it can't be found any more and is dropped
            if (achievement.IconStorageLocationId is { } existingLocation && existingLocation != locationId)
            {
                result.Warnings.Add($"{achievement.ApiName}: the media storage location changed; re-upload its other icon.");

                if (gray) { replaced.Add((achievement.IconFileId, existingLocation)); achievement.IconFileId = null; }
                else { replaced.Add((achievement.IconGrayFileId, existingLocation)); achievement.IconGrayFileId = null; }

                achievement.IconStorageLocationId = locationId;
            }

            if (gray)
            {
                replaced.Add((achievement.IconGrayFileId, achievement.IconStorageLocationId));
                achievement.IconGrayFileId = fileId;
                achievement.IconStorageLocationId ??= locationId;
            }
            else
            {
                replaced.Add((achievement.IconFileId, achievement.IconStorageLocationId));
                achievement.IconFileId = fileId;
                achievement.IconStorageLocationId ??= locationId;
                achievement.IconMimeType = AchievementIconStore.SniffMimeType(content);
            }

            achievement.UpdatedOn = now;
            touched.Add(achievement.Id);
            result.IconsSaved++;
        }

        result.Updated = touched.Count;

        if (unmatched.Count > 0)
            result.Warnings.Add($"{unmatched.Count} image(s) matched no achievement: {string.Join(", ", unmatched.Take(15))}{(unmatched.Count > 15 ? ", …" : "")}");

        await context.SaveChangesAsync(cancellationToken);

        foreach (var (fileId, locationId) in replaced)
        {
            try
            {
                await icons.DeleteAsync(fileId, locationId);
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Could not delete a replaced icon: {ex.Message}");
            }
        }

        logger.LogInformation("Uploaded {Count} achievement icons for game {GameId}", result.IconsSaved, gameId);

        return result;
    }

    static async Task<List<(string, byte[])>> ReadZipAsync(UploadedIconFile file, AchievementImportResult result, CancellationToken cancellationToken)
    {
        var images = new List<(string, byte[])>();

        try
        {
            using var zip = new ZipArchive(new MemoryStream(file.Content), ZipArchiveMode.Read);

            // achievement_images/ first, so its copy wins when a name appears twice
            var entries = zip.Entries
                .Where(e => e.Length > 0 && IsImage(e.Name))
                .OrderByDescending(e => e.FullName.Contains("achievement_images", StringComparison.OrdinalIgnoreCase))
                .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                if (entry.Length > AchievementIconStore.MaxIconBytes)
                {
                    result.Warnings.Add($"Skipped {entry.FullName}: larger than 2 MB.");
                    continue;
                }

                await using var stream = entry.Open();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                images.Add((entry.Name, buffer.ToArray()));
            }
        }
        catch (InvalidDataException ex)
        {
            result.Warnings.Add($"Skipped {file.FileName}: not a valid zip ({ex.Message}).");
        }

        return images;
    }

    /// <summary>The file name without extension of a URL or relative path, or null.</summary>
    internal static string? StemOf(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        var path = Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsolutePath
            : reference;

        var stem = Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);

        return string.IsNullOrWhiteSpace(stem) ? null : stem;
    }
}
