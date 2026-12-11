using Lapis.Launcher.Core.Saves;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK;
using Lapis.SDK.Helpers;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Saves.Sync;

/// <summary>What a game's last sync left: its save as it was then, and the snapshot that matched it.</summary>
public sealed record SaveSyncState(string Fingerprint, string Provider, string SnapshotId, DateTime SavedOn, DateTime SyncedOn);

/// <summary>What a sync did, for logs and the Manage section.</summary>
public enum SaveSyncOutcome
{
    /// <summary>No provider for the game, or none available.</summary>
    Skipped,

    /// <summary>Nothing newer anywhere, or no save files.</summary>
    UpToDate,

    /// <summary>A newer snapshot was restored over the game's saves.</summary>
    Restored,

    /// <summary>A newer snapshot was restored, after the unsynced local save was kept as a conflict snapshot.</summary>
    RestoredWithConflict,

    /// <summary>The local save is newer than every snapshot and was kept.</summary>
    KeptLocal,

    /// <summary>The save was stored in at least one provider.</summary>
    BackedUp,

    Failed,
}

/// <summary>
/// Syncs a game's saves with the providers its <see cref="SaveSyncPolicy"/> names
/// (<see cref="ISaveSyncProvider"/>), around launches: on <see cref="GameBeforeLaunchEvent"/> (after the SDK's own
/// server download) the newest snapshot of any of them is restored if it's newer than the last sync; on
/// <see cref="GameAfterExitEvent"/> a changed save is stored in each. Newest wins: a local save changed since the
/// last sync is kept when its files are newer than the snapshot, else kept as a conflict snapshot
/// (<c>SaveBackups/Conflicts/</c> in the data folder, never deleted) before the snapshot is restored. Without a
/// policy a record-only game uses the save folder, and a server game nothing more than the SDK's server sync.
/// Never throws into the launch.
/// </summary>
public sealed class SaveSyncCoordinator(
    GameRecordStore records,
    SaveArchiveService archives,
    IEnumerable<ISaveSyncProvider> providers,
    LapisStore store,
    IServiceProvider services,
    ILogger<SaveSyncCoordinator>? logger = null) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How long one provider call may take before the sync goes on without it.</summary>
    internal TimeSpan ProviderTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Where conflict snapshots go; the data folder's <c>SaveBackups/Conflicts</c>.</summary>
    internal string ConflictRoot { get; init; } = AppPaths.GetConfigPath("SaveBackups", "Conflicts");

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly List<IDisposable> _subscriptions = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IReadOnlyList<ISaveSyncProvider> Providers { get; } = providers.ToList();

    /// <summary>Raised after a sync, with the record id and what it did; on the syncing thread.</summary>
    public event Action<Guid, SaveSyncOutcome>? Synced;

    public void Start()
    {
        if (services.GetService<IPluginEventBus>() is not { } bus || _subscriptions.Count > 0)
            return;

        _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>((e, ct) => SafeAsync(() => RestoreAsync(e.GameId, ct))));
        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, ct) => SafeAsync(() => BackUpAsync(e.GameId, ct))));
    }

    /// <summary>The providers a record syncs with, in order: its policy's, else the default for its kind.</summary>
    public IReadOnlyList<string> PolicyFor(GameRecord record, bool serverGame) => PolicyFor(record.SaveSyncPolicy, serverGame);

    public IReadOnlyList<string> PolicyFor(SaveSyncPolicy? recordPolicy, bool serverGame)
    {
        if (recordPolicy is { } policy)
            return policy.Disabled ? [] : policy.Providers.ToList();

        return serverGame ? [] : [LocalFolderSync.ProviderKey];
    }

    public SaveSyncState? LastSync(Guid recordId)
    {
        try
        {
            return store.Get(StateKey(recordId)) is { } json ? JsonSerializer.Deserialize<SaveSyncState>(json, Json) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Restores the newest snapshot of <paramref name="gameId"/>'s providers when it's newer than the last sync.</summary>
    public async Task<SaveSyncOutcome> RestoreAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (await ResolveAsync(gameId, cancellationToken) is not { } target)
                return SaveSyncOutcome.Skipped;

            var available = Available(target);

            if (available.Count == 0)
                return Done(target, SaveSyncOutcome.Skipped);

            SaveSnapshot? latest = null;
            ISaveSyncProvider? holder = null;

            foreach (var provider in available)
            {
                var snapshot = await CallAsync(provider, ct => provider.GetLatestAsync(target, ct), cancellationToken);

                if (snapshot != null && (latest == null || snapshot.SavedOn > latest.SavedOn))
                    (latest, holder) = (snapshot, provider);
            }

            var last = LastSync(target.RecordId);

            if (latest == null || holder == null || (last != null && latest.SavedOn <= last.SavedOn))
                return Done(target, SaveSyncOutcome.UpToDate);

            using var work = new WorkFolder();

            var local = await archives.PackAsync(target, work.File("local.zip"));
            var localChanged = local != null && local.Fingerprint != last?.Fingerprint;

            if (localChanged && local!.NewestFile is { } newest && newest > latest.SavedOn)
            {
                _logger.LogInformation("[Sync] {Title}: the save here ({Local:u}) is newer than {Provider}'s ({Remote:u}); keeping it", target.Title, newest, holder.DisplayName, latest.SavedOn);
                return Done(target, SaveSyncOutcome.KeptLocal);
            }

            var downloaded = work.File("remote.zip");

            if (!await CallAsync(holder, async ct => await holder.DownloadAsync(target, latest, downloaded, ct), cancellationToken)
                || SaveArchiveService.Describe(downloaded) is not { } remote)
            {
                _logger.LogWarning("[Sync] {Title}: {Provider}'s newest save couldn't be fetched", target.Title, holder.DisplayName);
                return Done(target, SaveSyncOutcome.Failed);
            }

            if (local != null && remote.Fingerprint == local.Fingerprint)
            {
                Remember(target, remote.Fingerprint, latest);
                return Done(target, SaveSyncOutcome.UpToDate);
            }

            var conflict = false;

            if (localChanged)
            {
                var kept = Path.Combine(ConflictRoot, target.FolderName, $"{DateTime.UtcNow:yyyyMMdd'T'HHmmssfff'Z'}.zip");
                Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                File.Copy(local!.Path, kept);
                conflict = true;
                _logger.LogWarning("[Sync] {Title}: the save here changed since its last sync and {Provider} has a newer one; the one here is kept at {Path}", target.Title, holder.DisplayName, kept);
            }

            await archives.RestoreAsync(target, downloaded);
            Remember(target, remote.Fingerprint, latest);

            _logger.LogInformation("[Sync] {Title}: restored {Provider}'s save from {SavedOn:u}", target.Title, holder.DisplayName, latest.SavedOn);

            return Done(target, conflict ? SaveSyncOutcome.RestoredWithConflict : SaveSyncOutcome.Restored);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stores <paramref name="gameId"/>'s save in each of its providers when it changed since the last sync.</summary>
    public async Task<SaveSyncOutcome> BackUpAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (await ResolveAsync(gameId, cancellationToken) is not { } target)
                return SaveSyncOutcome.Skipped;

            var available = Available(target);

            if (available.Count == 0)
                return Done(target, SaveSyncOutcome.Skipped);

            using var work = new WorkFolder();

            var local = await archives.PackAsync(target, work.File("save.zip"));
            var last = LastSync(target.RecordId);

            if (local == null || local.Fingerprint == last?.Fingerprint)
                return Done(target, SaveSyncOutcome.UpToDate);

            var savedOn = DateTime.UtcNow;
            SaveSnapshot? stored = null;

            foreach (var provider in available)
            {
                var snapshot = await CallAsync(provider, ct => provider.UploadAsync(target, local.Path, savedOn, ct), cancellationToken);

                if (snapshot != null && (stored == null || snapshot.SavedOn > stored.SavedOn))
                    stored = snapshot;
            }

            if (stored == null)
                return Done(target, SaveSyncOutcome.Failed);

            Remember(target, local.Fingerprint, stored);
            _logger.LogInformation("[Sync] {Title}: save backed up ({Files} files)", target.Title, local.FileCount);

            return Done(target, SaveSyncOutcome.BackedUp);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The game behind a launch id: a record's own id (a record-only game), else the active server's game it's
    /// bound to (upstream's play flow, whose server saves the SDK syncs). Null when it isn't installed or has no
    /// manifest.
    /// </summary>
    public async Task<SaveSyncTarget?> ResolveAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        var serverKey = services.GetService<ServerProfileService>()?.ActiveServerKey
                        ?? ServerCatalogWriter.ServerKey(ServerProfileService.ActiveAddressOf(services));

        var record = await records.GetAsync(gameId, cancellationToken);
        var serverGame = false;

        if (record == null && !string.IsNullOrEmpty(serverKey))
        {
            record = await records.FindByBindingAsync(SourceProviders.LapisServer, serverKey, gameId.ToString("D").ToLowerInvariant(), cancellationToken);
            serverGame = record != null;
        }

        if (record?.BaseLayer?.RootPath is not { Length: > 0 } folder || !Directory.Exists(folder))
            return null;

        ManifestGame? manifest;

        try
        {
            manifest = ManifestHelper.Exists(folder, gameId) ? await ManifestHelper.ReadAsync<ManifestGame>(folder, gameId) : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Sync] {Title}'s manifest couldn't be read", record.Title);
            manifest = null;
        }

        if (manifest == null)
            return null;

        Guid? serverGameId = serverGame ? gameId
            : record.SourceBindings.FirstOrDefault(b => b.Provider == SourceProviders.LapisServer && b.Scope == serverKey) is { } binding
              && Guid.TryParse(binding.ExternalKey, out var bound) ? bound : null;

        return SaveTargetManifest.Create(record, gameId, folder, manifest, serverGameId, serverGame);
    }

    private List<ISaveSyncProvider> Available(SaveSyncTarget target)
    {
        var wanted = PolicyFor(target.Policy, target.SdkSyncsServer);

        return wanted
            .Select(key => Providers.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)))
            .Where(p => p != null && SafeAvailable(p, target))
            .Distinct()
            .ToList()!;
    }

    private bool SafeAvailable(ISaveSyncProvider provider, SaveSyncTarget target)
    {
        try
        {
            return provider.IsAvailable(target);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Sync] {Provider} couldn't say whether it's available", provider.DisplayName);
            return false;
        }
    }

    private async Task<T?> CallAsync<T>(ISaveSyncProvider provider, Func<CancellationToken, Task<T?>> call, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);

        try
        {
            return await call(timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[Sync] {Provider} failed", provider.DisplayName);
            return default;
        }
    }

    private void Remember(SaveSyncTarget target, string fingerprint, SaveSnapshot snapshot)
        => store.Set(StateKey(target.RecordId), JsonSerializer.Serialize(new SaveSyncState(fingerprint, snapshot.Provider, snapshot.Id, snapshot.SavedOn, DateTime.UtcNow), Json));

    private SaveSyncOutcome Done(SaveSyncTarget target, SaveSyncOutcome outcome)
    {
        try
        {
            Synced?.Invoke(target.RecordId, outcome);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Sync] A sync listener failed");
        }

        return outcome;
    }

    private async Task SafeAsync(Func<Task<SaveSyncOutcome>> sync)
    {
        try
        {
            await sync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Sync] Saves couldn't be synced");
        }
    }

    private static string StateKey(Guid recordId) => $"saves:sync:{recordId:D}";

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _subscriptions.Clear();
    }

    /// <summary>A temporary folder for one sync's archives, deleted after it.</summary>
    private sealed class WorkFolder : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "lapis-saves-" + Guid.NewGuid().ToString("N"));

        public WorkFolder() => Directory.CreateDirectory(_path);

        public string File(string name) => Path.Combine(_path, name);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_path, recursive: true);
            }
            catch
            {
            }
        }
    }
}
