using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.Launcher.Custom.Overlay;
using LANCommander.SDK;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// A game's achievements for the signed-in user, and the unlocks bridges report. Unlocks are queued in
/// <see cref="LapisStore"/> first and sent to <c>POST .../Achievements/Unlock</c> when the server can take
/// them, so nothing earned offline (or against a server without the feature yet) is lost. Lists and icons
/// are cached so the game page shows achievements offline. Progress toward achievements is merged into
/// <see cref="LapisStore"/> at once (it never goes back), shown live through <see cref="ProgressChanged"/>,
/// unlocks the achievement when it completes, and goes to <c>POST .../Achievements/Progress</c> in batches,
/// at most every <see cref="ProgressSyncWindow"/>, kept pending while offline.
/// </summary>
public sealed class AchievementService : IDisposable
{
    private static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(2);

    /// <summary>Progress reported within this window goes to the server in one request.</summary>
    public static readonly TimeSpan ProgressSyncWindow = TimeSpan.FromSeconds(2);

    private readonly LapisApiClient _api;
    private readonly LapisStore _store;
    private readonly LapisCapabilityService _capabilities;
    private readonly LapisUserContext _user;
    private readonly AchievementToastService? _toasts;
    private readonly ILogger<AchievementService> _logger;
    private readonly LapisDevTrace? _trace;
    private readonly LapisOverlayOptions? _overlay;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _cacheGate = new();
    private readonly SemaphoreSlim _progressSyncLock = new(1, 1);
    private readonly SemaphoreSlim _progressGate = new(1, 1);
    private readonly CoalescingTrigger _progressSync;
    private readonly Timer _syncTimer;

    public AchievementService(
        LapisApiClient api,
        LapisStore store,
        LapisCapabilityService capabilities,
        LapisUserContext user,
        ILogger<AchievementService> logger,
        AchievementToastService? toasts = null,
        LapisDevTrace? trace = null,
        LapisOverlayOptions? overlay = null)
    {
        _trace = trace;
        _overlay = overlay;
        _api = api;
        _store = store;
        _capabilities = capabilities;
        _user = user;
        _toasts = toasts;
        _logger = logger;
        _progressSync = new CoalescingTrigger(ProgressSyncWindow, () => SyncProgressAsync());
        _syncTimer = new Timer(_ => _ = SyncAsync(), null, SyncInterval, SyncInterval);
    }

    /// <summary>Raised, on any thread, with a game whose achievements changed.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Raised, on any thread, with a game and the achievements whose progress moved; the list itself is unchanged otherwise.</summary>
    public event Action<Guid, IReadOnlyList<AchievementProgressChange>>? ProgressChanged;

    /// <summary>The server tracks achievements (or did, last time it was reached).</summary>
    public bool IsAvailable => _capabilities.Has(LapisApi.Features.Achievements);

    /// <summary>
    /// The game's achievements: from the server when <paramref name="refresh"/> and online, else the cached
    /// list. Unlocks still queued show as unlocked. Null when there's nothing to show.
    /// </summary>
    public async Task<GameAchievementsResponse?> GetAsync(Guid gameId, bool refresh, CancellationToken cancellationToken = default)
    {
        var userId = await _user.GetUserIdAsync();

        if (userId == null)
            return null;

        GameAchievementsResponse? list = null;

        if (refresh && IsAvailable)
        {
            var result = await _api.GetAsync<GameAchievementsResponse>(LapisApi.Routes.GameAchievements(gameId), cancellationToken: cancellationToken);

            if (result.Succeeded)
            {
                list = result.Data!;
                WriteCache(userId.Value, gameId, list);
            }

            _trace?.Sync($"Fetched achievements for game {gameId}: {StatusText(result.Status)}{(list != null ? $", {list.Achievements.Count(a => a.Unlocked)} of {list.Achievements.Count} unlocked" : "; using the cache")}");
        }

        list ??= ReadCache(userId.Value, gameId);

        if (list == null)
            return null;

        ApplyPending(list, userId.Value, gameId);

        return list;
    }

    /// <summary>
    /// Records unlocks a bridge reported: queues the new ones, shows a toast for each when
    /// <paramref name="announce"/>, and sends them to the server. Already-unlocked ones are ignored unless
    /// <paramref name="force"/>, which queues them again (the server keeps the earliest time). Returns how
    /// many were queued.
    /// </summary>
    public async Task<int> ReportUnlocksAsync(Guid gameId, IReadOnlyCollection<BridgeAchievementUnlock> unlocks, bool announce, bool force = false)
    {
        if (unlocks.Count == 0)
            return 0;

        var userId = await _user.GetUserIdAsync();

        if (userId == null)
        {
            _logger.LogWarning("Achievement unlocks for game {GameId} arrived with no signed-in user; dropping {Count}", gameId, unlocks.Count);
            _trace?.Sync($"Dropped {unlocks.Count} unlocks for game {gameId}: no signed-in user");
            return 0;
        }

        var list = await GetAsync(gameId, refresh: false) ?? ReadCache(userId.Value, gameId);
        var fresh = new List<(BridgeAchievementUnlock Unlock, AchievementInfo? Info)>();

        lock (_cacheGate)
        {
            var known = list?.Achievements.ToDictionary(a => a.ApiName, StringComparer.Ordinal) ?? new Dictionary<string, AchievementInfo>();

            foreach (var group in unlocks.GroupBy(u => u.ApiName))
            {
                // The earliest report of an achievement wins, as on the server
                var unlock = group.MinBy(u => u.UnlockedAt)!;

                if (group.Count() > 1)
                    _trace?.Sync($"{unlock.ApiName}: {group.Count()} reports in one payload; keeping the earliest");

                known.TryGetValue(unlock.ApiName, out var info);

                if (info?.Unlocked == true && !force)
                {
                    _trace?.Sync($"{unlock.ApiName} skipped: duplicate unlock (already unlocked{(info.UnlockedAt is { } at ? " " + at.ToString("u") : "")})");
                    continue;
                }

                // Against a known schema, a name it lacks is noise the server would drop anyway
                if (list != null && list.Achievements.Count > 0 && info == null)
                {
                    _logger.LogDebug("Ignoring unlock of {ApiName}, which game {GameId}'s schema doesn't have", unlock.ApiName, gameId);
                    _trace?.Sync($"{unlock.ApiName} skipped: not in game {gameId}'s achievement schema");
                    continue;
                }

                _trace?.Sync($"{unlock.ApiName} queued{(force && info?.Unlocked == true ? " again (forced)" : "")}, unlocked {unlock.UnlockedAt:u}");

                _store.EnqueueUnlock(new PendingUnlock(userId.Value, gameId, unlock.ApiName, unlock.UnlockedAt));

                if (info is { Unlocked: false })
                {
                    info.Unlocked = true;
                    info.UnlockedAt = unlock.UnlockedAt;
                }

                fresh.Add((unlock, info));
            }

            if (list != null && fresh.Count > 0)
                WriteCache(userId.Value, gameId, list);
        }

        if (fresh.Count == 0)
            return 0;

        _logger.LogInformation("Game {GameId} unlocked {Achievements}", gameId, string.Join(", ", fresh.Select(f => f.Unlock.ApiName)));

        if (announce && _toasts != null)
        {
            foreach (var (unlock, info) in fresh)
            {
                var iconPath = info != null ? await GetIconPathAsync(info, gray: false) : null;

                _toasts.Show(new AchievementToast(info?.DisplayName is { Length: > 0 } name ? name : unlock.ApiName, info?.Description, iconPath)
                {
                    ApiName = unlock.ApiName,
                    GameId = gameId,
                });
            }
        }

        Changed?.Invoke(gameId);

        _ = SyncAsync();

        return fresh.Count;
    }

    /// <summary>
    /// Records progress a bridge reported: merges each report into the store (progress never goes back),
    /// tells the page through <see cref="ProgressChanged"/>, unlocks (once, through
    /// <see cref="ReportUnlocksAsync"/>) any achievement whose progress reached its maximum, and schedules a
    /// batched send. Reports for unlocked achievements, or names the schema lacks, are ignored. Returns how
    /// many achievements' progress moved.
    /// </summary>
    public async Task<int> ReportProgressAsync(Guid gameId, IReadOnlyCollection<BridgeAchievementProgress> reports, bool announce)
    {
        if (reports.Count == 0)
            return 0;

        var userId = await _user.GetUserIdAsync();

        if (userId == null)
        {
            _trace?.Sync($"Dropped {reports.Count} progress updates for game {gameId}: no signed-in user");
            return 0;
        }

        var changes = new List<AchievementProgressChange>();
        var completed = new List<BridgeAchievementUnlock>();
        var milestones = new List<(AchievementInfo? Info, string ApiName, int Current, int Max, int Percent)>();

        // One payload at a time, so two reports completing the same achievement unlock it once
        await _progressGate.WaitAsync();

        try
        {
            var list = await GetAsync(gameId, refresh: false);
            var known = list?.Achievements.GroupBy(a => a.ApiName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
                ?? new Dictionary<string, AchievementInfo>(StringComparer.Ordinal);

            foreach (var group in reports.Where(r => !string.IsNullOrWhiteSpace(r.ApiName)).GroupBy(r => r.ApiName, StringComparer.Ordinal))
            {
                known.TryGetValue(group.Key, out var info);

                if (info?.Unlocked == true)
                {
                    _trace?.Sync($"{group.Key} progress ignored: already unlocked");
                    continue;
                }

                if (list != null && list.Achievements.Count > 0 && info == null)
                {
                    _trace?.Sync($"{group.Key} progress ignored: not in game {gameId}'s achievement schema");
                    continue;
                }

                AchievementProgressRecord? stored = null;
                var moved = false;
                var previous = info?.CurrentProgress ?? 0;
                var reachedMax = false;

                foreach (var report in group.OrderBy(r => r.UpdatedAt))
                {
                    var (record, changed) = _store.MergeProgress(
                        new AchievementProgressRecord(userId.Value, gameId, group.Key, report.Current, report.Max, report.UpdatedAt),
                        schemaMax: info?.MaxProgress ?? 0);

                    stored = record;
                    moved |= changed;

                    if (AchievementProgressMath.IsComplete(record.CurrentProgress, record.MaxProgress))
                    {
                        completed.Add(new BridgeAchievementUnlock(group.Key, report.UpdatedAt));
                        reachedMax = true;
                        break;
                    }
                }

                if (stored == null)
                    continue;

                _trace?.Sync($"{group.Key} progress {stored.CurrentProgress}{(stored.MaxProgress > 0 ? " / " + stored.MaxProgress : "")}{(moved ? "" : " (no change)")}");

                if (!moved)
                    continue;

                changes.Add(new AchievementProgressChange(group.Key, stored.CurrentProgress, stored.MaxProgress));

                // A milestone toast for progress crossing 25%, 50%, ... (the unlock toasts at 100%); secrets stay secret
                if (announce && !reachedMax && info?.Hidden != true
                    && ProgressMilestones.Crossed(previous, stored.CurrentProgress, stored.MaxProgress, _overlay?.MilestoneStepPercent ?? 25) is { } percent)
                    milestones.Add((info, group.Key, stored.CurrentProgress, stored.MaxProgress, percent));

                if (info != null)
                {
                    info.CurrentProgress = stored.CurrentProgress;
                    info.MaxProgress = stored.MaxProgress;
                }
            }

            if (changes.Count > 0)
            {
                ProgressChanged?.Invoke(gameId, changes);
                _progressSync.Trigger();
            }

            if (_toasts != null)
            {
                foreach (var (info, apiName, current, max, percent) in milestones)
                {
                    var iconPath = info != null ? await GetIconPathAsync(info, gray: true) : null;

                    _toasts.Show(new AchievementToast(info?.DisplayName is { Length: > 0 } name ? name : apiName, info?.Description, iconPath)
                    {
                        Kind = AchievementToastKind.Milestone,
                        ApiName = apiName,
                        GameId = gameId,
                        Current = current,
                        Max = max,
                        MilestonePercent = percent,
                    });
                }
            }

            // Completed: the standard unlock (queue, toast, server); the unlock it records stops later reports
            if (completed.Count > 0)
                await ReportUnlocksAsync(gameId, completed, announce);
        }
        finally
        {
            _progressGate.Release();
        }

        return changes.Count;
    }

    /// <summary>
    /// Sends progress waiting for the server, one request per game, when it takes progress
    /// (<see cref="LapisApi.Features.AchievementProgress"/>). Offline, or on failure, it stays pending for the
    /// next window or the periodic sync.
    /// </summary>
    public async Task SyncProgressAsync(CancellationToken cancellationToken = default)
    {
        if (!_api.IsOnline || !_capabilities.Has(LapisApi.Features.AchievementProgress))
            return;

        await _progressSyncLock.WaitAsync(cancellationToken);

        try
        {
            var userId = await _user.GetUserIdAsync();

            if (userId == null)
                return;

            foreach (var game in _store.GetProgress(userId.Value, pendingOnly: true).GroupBy(p => p.GameId))
            {
                var batch = game.ToList();
                var request = new AchievementProgressRequest
                {
                    Progress = batch.Select(p => new AchievementProgressUpdate
                    {
                        ApiName = p.ApiName,
                        CurrentProgress = p.CurrentProgress,
                        MaxProgress = p.MaxProgress,
                        UpdatedAt = p.UpdatedAt,
                    }).ToList(),
                };

                var result = await _api.PostAsync<AchievementProgressResponse>(LapisApi.Routes.AchievementProgress(game.Key), request, cancellationToken);

                _trace?.Sync($"Sent progress of {batch.Count} achievements for game {game.Key}: {StatusText(result.Status)}");

                if (!result.Succeeded)
                {
                    _logger.LogDebug("Couldn't send progress for game {GameId} ({Status}); keeping it pending", game.Key, result.Status);

                    if (result.IsTransient)
                        return;

                    continue;
                }

                // Unknown names are settled too: the server will never take them
                _store.MarkProgressSent(batch);

                var response = result.Data!;

                if (response.Unlocked.Count > 0)
                {
                    _trace?.Sync($"Server unlocked {string.Join(", ", response.Unlocked)} from progress");
                    await GetAsync(game.Key, refresh: true, cancellationToken);
                    Changed?.Invoke(game.Key);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Achievement progress sync failed");
        }
        finally
        {
            _progressSyncLock.Release();
        }
    }

    /// <summary>Forgets the cached list for a game, so the next read comes from the server.</summary>
    public async Task ForgetCacheAsync(Guid gameId)
    {
        if (await _user.GetUserIdAsync() is { } userId)
            _store.Set(CacheKey(userId, gameId), null);
    }

    /// <summary>
    /// Sends queued unlocks, waiting for a sync already under way rather than skipping, then reloads the
    /// game's list from the server. For the Refresh and Force Full Resync buttons.
    /// </summary>
    public async Task<GameAchievementsResponse?> SyncAndReloadAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await _syncLock.WaitAsync(cancellationToken);
        _syncLock.Release();

        await SyncAsync(cancellationToken);

        var list = await GetAsync(gameId, refresh: true, cancellationToken);
        Changed?.Invoke(gameId);

        return list;
    }

    /// <summary>Sends queued unlocks to the server. Safe to call often; does nothing offline.</summary>
    public async Task SyncAsync(CancellationToken cancellationToken = default)
    {
        if (!_api.IsOnline || !IsAvailable)
        {
            _trace?.Sync(!_api.IsOnline ? "Sync skipped: offline" : "Sync skipped: the server doesn't track achievements");
            return;
        }

        if (!await _syncLock.WaitAsync(0, cancellationToken))
            return;

        try
        {
            var userId = await _user.GetUserIdAsync();

            if (userId == null)
                return;

            foreach (var game in _store.GetPendingUnlocks(userId.Value).GroupBy(p => p.GameId))
            {
                var request = new AchievementUnlockRequest
                {
                    Unlocks = game.Select(p => new AchievementUnlock { ApiName = p.ApiName, UnlockedAt = p.UnlockedAt }).ToList(),
                };

                var result = await _api.PostAsync<AchievementUnlockResponse>(LapisApi.Routes.UnlockAchievements(game.Key), request, cancellationToken);

                _trace?.Sync($"Sent {request.Unlocks.Count} unlocks for game {game.Key} ({string.Join(", ", request.Unlocks.Select(u => u.ApiName))}): {StatusText(result.Status)}");

                if (!result.Succeeded)
                {
                    _logger.LogDebug("Couldn't send {Count} unlocks for game {GameId} ({Status}); keeping them queued", request.Unlocks.Count, game.Key, result.Status);

                    if (result.IsTransient)
                        return;

                    continue;
                }

                var response = result.Data!;

                _store.RemovePendingUnlocks(userId.Value, game.Key, response.Unlocked.Concat(response.AlreadyUnlocked).Concat(response.Unknown));

                _trace?.Sync($"Server: {response.Unlocked.Count} unlocked, {response.AlreadyUnlocked.Count} already unlocked, {response.Unknown.Count} unknown");

                if (response.Unknown.Count > 0)
                    _logger.LogInformation("The server doesn't know {Achievements} for game {GameId}; dropped", string.Join(", ", response.Unknown), game.Key);

                // Pick up the server's view, including unlock times it kept
                await GetAsync(game.Key, refresh: true, cancellationToken);
                Changed?.Invoke(game.Key);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Achievement sync failed");
        }
        finally
        {
            _syncLock.Release();
        }

        // Progress held back while offline goes too
        await SyncProgressAsync(cancellationToken);
    }

    /// <summary>A local file holding the achievement's icon, downloading it once; null when there is none.</summary>
    public async Task<string?> GetIconPathAsync(AchievementInfo achievement, bool gray, CancellationToken cancellationToken = default)
    {
        var url = gray ? achievement.IconGrayUrl ?? achievement.IconUrl : achievement.IconUrl;

        if (string.IsNullOrWhiteSpace(url))
            return null;

        var path = Path.Combine(IconDirectory, $"{achievement.Id}{(gray && achievement.IconGrayUrl != null ? "-gray" : "")}.img");

        if (File.Exists(path))
            return path;

        var bytes = await _api.GetBytesAsync(url, cancellationToken);

        if (bytes == null || bytes.Length == 0)
            return File.Exists(path) ? path : null;

        // Unlocks arriving together fetch the same icon at once: each writes its own temp file, and the
        // first to finish wins the move
        var temp = Path.Combine(IconDirectory, $"{Path.GetFileNameWithoutExtension(path)}.{Guid.NewGuid():N}.img.tmp");

        try
        {
            Directory.CreateDirectory(IconDirectory);

            await File.WriteAllBytesAsync(temp, bytes, cancellationToken);

            try
            {
                File.Move(temp, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another request cached it first; same icon
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Couldn't cache icon {Url}", url);
            return File.Exists(path) ? path : null;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file is harmless
        }
    }

    internal static string StatusText(System.Net.HttpStatusCode? status)
        => status is { } code ? $"{(int)code} {code}" : "no response";

    private static string IconDirectory => AppPaths.GetConfigPath("Cache", "Lapis", "Achievements");

    /// <summary>Overlays what the launcher knows and the server may not yet: queued unlocks and local progress.</summary>
    private void ApplyPending(GameAchievementsResponse list, Guid userId, Guid gameId)
    {
        foreach (var pending in _store.GetPendingUnlocks(userId, gameId))
        {
            var info = list.Achievements.FirstOrDefault(a => a.ApiName == pending.ApiName);

            if (info is { Unlocked: false })
            {
                info.Unlocked = true;
                info.UnlockedAt = pending.UnlockedAt;
            }
        }

        // Progress from this PC, which may be ahead of the server's; the furthest wins
        foreach (var progress in _store.GetProgress(userId, gameId))
        {
            if (list.Achievements.FirstOrDefault(a => a.ApiName == progress.ApiName) is not { } info)
                continue;

            info.MaxProgress = AchievementProgressMath.MergeMax(info.MaxProgress, 0, progress.MaxProgress);
            info.CurrentProgress = AchievementProgressMath.MergeCurrent(info.CurrentProgress, progress.CurrentProgress, info.MaxProgress);
        }

        foreach (var info in list.Achievements.Where(a => a.Unlocked && a.MaxProgress > 0))
            info.CurrentProgress = info.MaxProgress;
    }

    private GameAchievementsResponse? ReadCache(Guid userId, Guid gameId)
    {
        try
        {
            return _store.Get(CacheKey(userId, gameId)) is { } json
                ? JsonSerializer.Deserialize<GameAchievementsResponse>(json, LapisApiClient.Json)
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring unreadable cached achievements for {GameId}", gameId);
            return null;
        }
    }

    private void WriteCache(Guid userId, Guid gameId, GameAchievementsResponse list)
    {
        try
        {
            _store.Set(CacheKey(userId, gameId), JsonSerializer.Serialize(list, LapisApiClient.Json));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't cache achievements for {GameId}", gameId);
        }
    }

    private string CacheKey(Guid userId, Guid gameId) => $"achievements:{_capabilities.ServerKey}:{userId}:{gameId}";

    public void Dispose()
    {
        _progressSync.Dispose();
        _syncTimer.Dispose();
        _syncLock.Dispose();
    }
}

/// <summary>An achievement's progress moved: now <see cref="Current"/> of <see cref="Max"/>.</summary>
public sealed record AchievementProgressChange(string ApiName, int Current, int Max);
