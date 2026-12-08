using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>One achievement read from a source, with its icons already fetched.</summary>
public sealed record ImportedAchievement(
    string ApiName,
    string DisplayName,
    string? Description,
    bool Hidden,
    byte[]? Icon,
    byte[]? IconGray,
    string? IconSourceUrl,
    string? IconGraySourceUrl,
    int MaxProgress = 0);

/// <summary>What an import changed.</summary>
public sealed class AchievementImportResult
{
    public string Source { get; init; } = "";
    public int Added { get; set; }
    public int Updated { get; set; }
    public int IconsSaved { get; set; }

    /// <summary>Achievements already stored that the source no longer has; kept, with their unlocks.</summary>
    public List<string> NotInSource { get; } = [];

    public List<string> Warnings { get; } = [];

    public string Summary =>
        $"{Added} added, {Updated} updated, {IconsSaved} icons saved"
        + (NotInSource.Count > 0 ? $", {NotInSource.Count} not in the {Source} schema (kept)" : "")
        + (Warnings.Count > 0 ? $", {Warnings.Count} warning(s)" : "");
}

/// <summary>Writes an imported schema into <c>Lapis_GameAchievements</c>, matching by API name.</summary>
public sealed class AchievementSchemaWriter(LapisDatabase database, AchievementIconStore icons)
{
    public async Task<AchievementImportResult> WriteAsync(
        Guid gameId,
        string source,
        IReadOnlyList<ImportedAchievement> imported,
        AchievementImportResult result,
        CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var existing = await context.GameAchievements
            .Where(a => a.GameId == gameId)
            .ToDictionaryAsync(a => a.ApiName, StringComparer.Ordinal, cancellationToken);

        var now = DateTime.UtcNow;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var replacedFiles = new List<(Guid? FileId, Guid? LocationId)>();

        for (var i = 0; i < imported.Count; i++)
        {
            var item = imported[i];

            if (string.IsNullOrWhiteSpace(item.ApiName) || !seen.Add(item.ApiName))
                continue;

            if (item.ApiName.Length > 191)
            {
                result.Warnings.Add($"Skipped '{item.ApiName[..40]}…': the API name is longer than 191 characters.");
                continue;
            }

            if (!existing.TryGetValue(item.ApiName, out var achievement))
            {
                achievement = new GameAchievement { Id = Guid.NewGuid(), GameId = gameId, ApiName = item.ApiName, CreatedOn = now };
                context.GameAchievements.Add(achievement);
                result.Added++;
            }
            else
                result.Updated++;

            achievement.DisplayName = Truncate(string.IsNullOrWhiteSpace(item.DisplayName) ? item.ApiName : item.DisplayName, 256)!;
            achievement.Description = item.Description is null ? null : Truncate(item.Description, 2048);
            achievement.Hidden = item.Hidden;
            achievement.SortOrder = i;
            achievement.Source = source;

            // A source that says nothing about progress (Steam's schema never does) keeps what an earlier import set
            if (item.MaxProgress > 0)
                achievement.MaxProgress = item.MaxProgress;
            achievement.UpdatedOn = now;

            if (item.Icon is { Length: > 0 })
            {
                var (fileId, locationId) = await icons.SaveAsync(item.Icon, cancellationToken);
                replacedFiles.Add((achievement.IconFileId, achievement.IconStorageLocationId));
                achievement.IconFileId = fileId;
                achievement.IconStorageLocationId = locationId;
                achievement.IconMimeType = AchievementIconStore.SniffMimeType(item.Icon);
                result.IconsSaved++;
            }

            // The source reference (URL, or a relative path in a Goldberg json) is kept even when the icon
            // couldn't be fetched, so an icon upload can match it by file name later
            if (!string.IsNullOrWhiteSpace(item.IconSourceUrl))
                achievement.IconSourceUrl = Truncate(item.IconSourceUrl, 2048);

            if (!string.IsNullOrWhiteSpace(item.IconGraySourceUrl))
                achievement.IconGraySourceUrl = Truncate(item.IconGraySourceUrl, 2048);

            if (item.IconGray is { Length: > 0 })
            {
                var (fileId, locationId) = await icons.SaveAsync(item.IconGray, cancellationToken);
                // Both icons share one location; the first saved sets it
                replacedFiles.Add((achievement.IconGrayFileId, achievement.IconStorageLocationId));
                achievement.IconGrayFileId = fileId;
                achievement.IconStorageLocationId ??= locationId;
                result.IconsSaved++;
            }
        }

        result.NotInSource.AddRange(existing.Keys.Where(k => !seen.Contains(k)).OrderBy(k => k, StringComparer.Ordinal));

        await context.SaveChangesAsync(cancellationToken);

        // Old icon files go once the new ones are recorded
        foreach (var (fileId, locationId) in replacedFiles)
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

        return result;
    }

    static string? Truncate(string? value, int length) => value is null ? null : (value.Length <= length ? value : value[..length]);
}
