using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>Reads achievement schemas and records users' unlocks.</summary>
public sealed class AchievementService(LapisDatabase database, AchievementIconStore icons)
{
    /// <summary>A game's schema for the admin UI, with how many users unlocked each.</summary>
    public async Task<IReadOnlyList<(GameAchievement Achievement, int Unlocks)>> GetSchemaAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var rows = await context.GameAchievements.AsNoTracking()
            .Where(a => a.GameId == gameId)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.DisplayName)
            .Select(a => new { Achievement = a, Unlocks = a.Unlocks.Count })
            .ToListAsync(cancellationToken);

        return rows.Select(r => (r.Achievement, r.Unlocks)).ToList();
    }

    /// <summary>A game's achievements as <paramref name="userId"/> sees them.</summary>
    public async Task<GameAchievementsResponse> GetForUserAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var achievements = await context.GameAchievements.AsNoTracking()
            .Where(a => a.GameId == gameId)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.DisplayName)
            .ToListAsync(cancellationToken);

        var ids = achievements.Select(a => a.Id).ToList();

        var unlocks = await context.UserAchievements.AsNoTracking()
            .Where(u => u.UserId == userId && ids.Contains(u.GameAchievementId))
            .ToDictionaryAsync(u => u.GameAchievementId, u => u.UnlockedAt, cancellationToken);

        return new GameAchievementsResponse
        {
            GameId = gameId,
            Achievements = achievements.Select(a =>
            {
                var unlocked = unlocks.TryGetValue(a.Id, out var unlockedAt);

                return new AchievementInfo
                {
                    Id = a.Id,
                    ApiName = a.ApiName,
                    DisplayName = a.DisplayName,
                    // A hidden achievement keeps its secret until it's unlocked
                    Description = a.Hidden && !unlocked ? null : a.Description,
                    Hidden = a.Hidden,
                    SortOrder = a.SortOrder,
                    IconUrl = a.IconFileId != null ? LapisApi.Routes.AchievementIcon(a.Id) : null,
                    IconGrayUrl = a.IconGrayFileId != null ? LapisApi.Routes.AchievementIcon(a.Id) + "?variant=gray" : null,
                    Unlocked = unlocked,
                    UnlockedAt = unlocked ? unlockedAt : null,
                };
            }).ToList(),
        };
    }

    /// <summary>
    /// Records unlocks for <paramref name="userId"/>. Idempotent: an achievement already unlocked
    /// keeps the earlier time. Unknown names are reported, not stored.
    /// </summary>
    public Task<AchievementUnlockResponse> UnlockAsync(Guid gameId, Guid userId, IReadOnlyList<AchievementUnlock> unlocks, CancellationToken cancellationToken = default) =>
        UnlockAsync(gameId, userId, unlocks, retry: true, cancellationToken);

    async Task<AchievementUnlockResponse> UnlockAsync(Guid gameId, Guid userId, IReadOnlyList<AchievementUnlock> unlocks, bool retry, CancellationToken cancellationToken)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var schema = await context.GameAchievements
            .Where(a => a.GameId == gameId)
            .Select(a => new { a.Id, a.ApiName })
            .ToDictionaryAsync(a => a.ApiName, a => a.Id, StringComparer.Ordinal, cancellationToken);

        var ids = schema.Values.ToList();

        var existing = await context.UserAchievements
            .Where(u => u.UserId == userId && ids.Contains(u.GameAchievementId))
            .ToDictionaryAsync(u => u.GameAchievementId, cancellationToken);

        var now = DateTime.UtcNow;
        var response = new AchievementUnlockResponse();

        foreach (var unlock in unlocks.Where(u => !string.IsNullOrWhiteSpace(u.ApiName)).DistinctBy(u => u.ApiName))
        {
            if (!schema.TryGetValue(unlock.ApiName, out var achievementId))
            {
                response.Unknown.Add(unlock.ApiName);
                continue;
            }

            var at = unlock.UnlockedAt is { } time ? Utc(time) : now;

            if (at > now)
                at = now;

            if (existing.TryGetValue(achievementId, out var current))
            {
                if (at < current.UnlockedAt)
                    current.UnlockedAt = at;

                response.AlreadyUnlocked.Add(unlock.ApiName);
                continue;
            }

            var created = new UserAchievement { Id = Guid.NewGuid(), UserId = userId, GameAchievementId = achievementId, UnlockedAt = at };
            context.UserAchievements.Add(created);
            existing[achievementId] = created;
            response.Unlocked.Add(unlock.ApiName);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (retry && response.Unlocked.Count > 0)
        {
            // A concurrent request recorded the same unlock first; the unique index kept one row.
            // Retry once so the caller still gets an accurate answer.
            return await UnlockAsync(gameId, userId, unlocks, retry: false, cancellationToken);
        }

        return response;
    }

    /// <summary>Removes a game's achievement (and its unlocks and icons).</summary>
    public async Task DeleteAsync(Guid achievementId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var achievement = await context.GameAchievements.FirstOrDefaultAsync(a => a.Id == achievementId, cancellationToken);

        if (achievement == null)
            return;

        context.GameAchievements.Remove(achievement);
        await context.SaveChangesAsync(cancellationToken);

        await icons.DeleteAsync(achievement.IconFileId, achievement.IconStorageLocationId);
        await icons.DeleteAsync(achievement.IconGrayFileId, achievement.IconStorageLocationId);
    }

    /// <summary>An achievement's icon file and MIME type, or null.</summary>
    public async Task<(string Path, string MimeType)?> GetIconAsync(Guid achievementId, bool gray, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var achievement = await context.GameAchievements.AsNoTracking().FirstOrDefaultAsync(a => a.Id == achievementId, cancellationToken);

        if (achievement?.IconStorageLocationId is not { } locationId)
            return null;

        var fileId = gray ? achievement.IconGrayFileId : achievement.IconFileId;

        if (fileId is not { } id || await icons.FindAsync(id, locationId) is not { } path)
            return null;

        // Each icon is sniffed on its own: the gray one may differ in format
        var header = new byte[12];
        await using (var stream = File.OpenRead(path))
            _ = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);

        return (path, AchievementIconStore.SniffMimeType(header));
    }

    static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
