using LANCommander.Custom.Contracts.Saves;
using LANCommander.SDK;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using LANCommander.Server.Custom.Devices;
using LANCommander.Server.Data;
using LANCommander.Server.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Saves;

/// <summary>
/// Lapis's view of upstream's cloud saves: the device each came from, the save it was played from, its
/// branch status (<see cref="SaveBranchStatus"/>) and what its archive holds. Kept in
/// <c>Lapis_SaveMetadata</c>; upstream's <c>GameSaves</c> rows and endpoints are untouched.
/// </summary>
public sealed class LapisSaveService(
    LapisDatabase database,
    IDbContextFactory<DatabaseContext> upstreamFactory,
    ClientDeviceService devices,
    ILogger<LapisSaveService> logger)
{
    /// <summary>Most unread archives a listing reads; the rest wait for the next listing.</summary>
    const int MaxIndexPerListing = 25;

    /// <summary>
    /// Records an upload upstream just stored: its device, parent and archive index. A rollback marks every
    /// newer active save of the game <see cref="SaveBranchStatus.Debranched"/>. Answers with
    /// <see cref="LapisSaveHeaders.SaveId"/>.
    /// </summary>
    public async Task RecordUploadAsync(Guid saveId, Guid gameId, Guid userId, HttpContext? httpContext, CancellationToken cancellationToken = default)
    {
        if (httpContext != null && !httpContext.Response.HasStarted)
            httpContext.Response.Headers[LapisSaveHeaders.SaveId] = saveId.ToString();

        var device = await devices.FromRequestAsync(httpContext, userId, cancellationToken);

        Guid? parentId = Guid.TryParse(httpContext?.Request.Headers[LapisSaveHeaders.ParentSaveId].ToString(), out var parsed) && parsed != saveId ? parsed : null;
        var rollback = httpContext?.Request.Headers[LapisSaveHeaders.Rollback].ToString() is "1" or "true";

        await using var upstream = await upstreamFactory.CreateDbContextAsync(cancellationToken);

        var save = await upstream.Set<GameSave>().AsNoTracking().Include(s => s.StorageLocation)
            .FirstOrDefaultAsync(s => s.Id == saveId, cancellationToken);

        if (save == null)
            return;

        GameSave? parent = null;

        if (parentId is { } pid)
        {
            parent = await upstream.Set<GameSave>().AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == pid && s.UserId == userId && s.GameId == gameId, cancellationToken);

            if (parent == null)
                logger.LogDebug("Save {SaveId}: parent {ParentId} isn't one of this user's saves of the game; recorded without it", saveId, pid);
        }

        await using var context = await database.CreateAsync(cancellationToken);

        var metadata = await context.SaveMetadata.FirstOrDefaultAsync(m => m.GameSaveId == saveId, cancellationToken);

        if (metadata == null)
        {
            metadata = new SaveMetadata { GameSaveId = saveId };
            context.SaveMetadata.Add(metadata);
        }

        metadata.ClientDeviceId = device?.Id;
        metadata.ParentSaveId = parent?.Id;
        metadata.IsRollback = rollback && parent != null;
        metadata.BranchStatus = SaveBranchStatus.Active;
        Index(metadata, save);

        if (metadata.IsRollback)
        {
            var skipped = await upstream.Set<GameSave>().AsNoTracking()
                .Where(s => s.UserId == userId && s.GameId == gameId && s.Id != saveId && s.CreatedOn > parent!.CreatedOn)
                .Select(s => s.Id)
                .ToListAsync(cancellationToken);

            var existing = await context.SaveMetadata.Where(m => skipped.Contains(m.GameSaveId)).ToDictionaryAsync(m => m.GameSaveId, cancellationToken);

            foreach (var id in skipped)
            {
                if (!existing.TryGetValue(id, out var row))
                    context.SaveMetadata.Add(row = new SaveMetadata { GameSaveId = id });

                row.BranchStatus = SaveBranchStatus.Debranched;
            }

            logger.LogInformation("Save {SaveId} rolls game {GameId} back to save {ParentId} for user {UserId}; {Count} newer saves debranched",
                saveId, gameId, parent!.Id, userId, skipped.Count);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Records the device a play session was started from.</summary>
    public async Task RecordPlaySessionAsync(Guid sessionId, Guid userId, HttpContext? httpContext, CancellationToken cancellationToken = default)
    {
        if (await devices.FromRequestAsync(httpContext, userId, cancellationToken) is not { } device)
            return;

        await using var context = await database.CreateAsync(cancellationToken);

        if (await context.PlaySessionDevices.AnyAsync(p => p.PlaySessionId == sessionId, cancellationToken))
            return;

        context.PlaySessionDevices.Add(new PlaySessionDevice { PlaySessionId = sessionId, ClientDeviceId = device.Id });
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The id of the user's newest save of a game (what <c>/Latest/Download</c> sends).</summary>
    public async Task<Guid?> GetLatestSaveIdAsync(Guid userId, Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var upstream = await upstreamFactory.CreateDbContextAsync(cancellationToken);

        return await upstream.Set<GameSave>().AsNoTracking()
            .Where(s => s.UserId == userId && s.GameId == gameId)
            .OrderByDescending(s => s.CreatedOn)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The user's saves of a game, newest first, without file lists.</summary>
    public async Task<GameSavesResponse> GetGameSavesAsync(Guid userId, Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var upstream = await upstreamFactory.CreateDbContextAsync(cancellationToken);

        var saves = await upstream.Set<GameSave>().AsNoTracking().Include(s => s.StorageLocation)
            .Where(s => s.UserId == userId && s.GameId == gameId)
            .OrderByDescending(s => s.CreatedOn)
            .ToListAsync(cancellationToken);

        var rows = await LoadAndIndexAsync(saves, MaxIndexPerListing, cancellationToken);

        return new GameSavesResponse
        {
            GameId = gameId,
            Saves = saves.Select((s, i) => ToInfo(s, i == 0, rows.GetValueOrDefault(s.Id), withFiles: false)).ToList(),
        };
    }

    /// <summary>One save with every save path's files; null when it isn't the user's (or, for administrators, anyone's).</summary>
    public async Task<CloudSaveInfo?> GetContentsAsync(Guid userId, bool administrator, Guid saveId, CancellationToken cancellationToken = default)
    {
        await using var upstream = await upstreamFactory.CreateDbContextAsync(cancellationToken);

        var save = await upstream.Set<GameSave>().AsNoTracking().Include(s => s.StorageLocation)
            .FirstOrDefaultAsync(s => s.Id == saveId && (administrator || s.UserId == userId), cancellationToken);

        if (save == null)
            return null;

        var latest = await upstream.Set<GameSave>().AsNoTracking()
            .Where(s => s.UserId == save.UserId && s.GameId == save.GameId)
            .OrderByDescending(s => s.CreatedOn)
            .Select(s => s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var rows = await LoadAndIndexAsync([save], 1, cancellationToken);

        return ToInfo(save, latest == save.Id, rows.GetValueOrDefault(save.Id), withFiles: true);
    }

    /// <summary>The Lapis rows of these saves, with their devices, reading up to <paramref name="maxIndex"/> unread archives.</summary>
    async Task<Dictionary<Guid, SaveMetadata>> LoadAndIndexAsync(List<GameSave> saves, int maxIndex, CancellationToken cancellationToken)
    {
        var ids = saves.Select(s => s.Id).ToList();

        await using var context = await database.CreateAsync(cancellationToken);

        var rows = await context.SaveMetadata.Include(m => m.ClientDevice)
            .Where(m => ids.Contains(m.GameSaveId))
            .ToDictionaryAsync(m => m.GameSaveId, cancellationToken);

        var indexed = 0;

        foreach (var save in saves)
        {
            if (indexed >= maxIndex)
                break;

            if (rows.TryGetValue(save.Id, out var row) && row.IndexedOn != null)
                continue;

            if (row == null)
            {
                row = new SaveMetadata { GameSaveId = save.Id };
                context.SaveMetadata.Add(row);
                rows[save.Id] = row;
            }

            Index(row, save);
            indexed++;
        }

        if (indexed > 0)
        {
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // Another request indexed (or upstream deleted) one of them meanwhile; this listing still has its copy
                logger.LogDebug(ex, "Could not store save archive indexes");
            }
        }

        return rows;
    }

    /// <summary>Reads the save's archive into its row. A missing or unreadable archive leaves it unindexed.</summary>
    void Index(SaveMetadata row, GameSave save)
    {
        try
        {
            if (save.GameId is not { } gameId || save.StorageLocation == null)
                return;

            var path = AppPaths.ResolveStorageLocationPath(save.StorageLocation.Path, save.UserId.ToString(), gameId.ToString(), save.Id.ToString());

            if (!File.Exists(path))
                return;

            using var stream = File.OpenRead(path);
            var index = SaveArchiveIndex.Read(stream);

            row.IndexJson = index.ToJson();
            row.FileCount = index.FileCount;
            row.IndexedOn = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the archive of save {SaveId}", save.Id);
        }
    }

    static CloudSaveInfo ToInfo(GameSave save, bool latest, SaveMetadata? row, bool withFiles)
    {
        var index = SaveArchiveIndex.FromJson(row?.IndexJson);

        if (index != null && !withFiles)
            index = index.WithoutFiles();

        return new CloudSaveInfo
        {
            Id = save.Id,
            GameId = save.GameId ?? Guid.Empty,
            CreatedOn = save.CreatedOn,
            Size = save.Size,
            Platforms = save.Platforms.ToString(),
            IsLatest = latest,
            ParentSaveId = row?.ParentSaveId,
            BranchStatus = row?.BranchStatus ?? SaveBranchStatus.Active,
            IsRollback = row?.IsRollback ?? false,
            DeviceId = row?.ClientDevice?.DeviceId,
            DeviceName = row?.ClientDevice?.Name,
            DeviceOs = row?.ClientDevice?.Os,
            Paths = index?.Paths ?? [],
            RegistryFiles = index?.RegistryFiles ?? [],
            FileCount = index?.FileCount ?? 0,
            Indexed = index != null,
        };
    }
}
