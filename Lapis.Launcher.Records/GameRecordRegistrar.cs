using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Launching;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Records;

/// <summary>
/// <see cref="IGameRecordRegistrar"/> over records.db: what the transfer manager, the post-acquisition pipeline
/// and the launcher write to a game's record. The state lives in the record's <see cref="GameInstallation"/> row
/// and every change goes through <see cref="GameStateTransitions"/>.
/// </summary>
public sealed class GameRecordRegistrar(
    IDbContextFactory<LapisRecordsContext> contexts,
    GameRecordStore store,
    TimeProvider? time = null,
    ILogger<GameRecordRegistrar>? logger = null) : IGameRecordRegistrar
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>The providers whose bindings a transfer makes: a record held only by these is the transfer's own.</summary>
    private static bool IsTransferSource(string provider) => provider.StartsWith("depot", StringComparison.Ordinal) || provider is "p2p" or "swarm";

    public async Task<EnsuredRecord> EnsureRecordAsync(RecordSeed seed, CancellationToken cancellationToken = default)
    {
        if (seed.Key.IsEmpty)
            throw new ArgumentException("A transfer needs a catalog key.", nameof(seed));

        await store.MigrateAsync(cancellationToken).ConfigureAwait(false);

        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow().UtcDateTime;
        var key = seed.Key.ToString();
        var provider = seed.Source.DriverKey;
        var scope = seed.Source.Scope ?? "";
        var external = string.IsNullOrEmpty(seed.Source.ExternalKey) ? key : seed.Source.ExternalKey;

        GameRecord? record = null;
        var created = false;

        // 1. This source's game is already bound (a retry), 2. a record holds the key (Discover, a server), 3. new
        var binding = await context.SourceBindings.FirstOrDefaultAsync(b => b.Provider == provider && b.Scope == scope && b.ExternalKey == external, cancellationToken).ConfigureAwait(false);

        if (binding != null)
            record = await LoadAsync(context, binding.GameRecordId, cancellationToken).ConfigureAwait(false);

        if (record == null && await RecordReconciler.FindHolderAsync(context, key, cancellationToken).ConfigureAwait(false) is { } holder)
            record = await LoadAsync(context, holder, cancellationToken).ConfigureAwait(false);

        if (record == null)
        {
            record = new GameRecord { CanonicalId = key, Title = seed.Title, CreatedOn = now, UpdatedOn = now };
            context.GameRecords.Add(record);
            created = true;
        }
        else if (string.IsNullOrWhiteSpace(record.Title))
        {
            record.Title = seed.Title;
        }

        if (record.SourceBindings.All(b => !(b.Provider == provider && b.Scope == scope && b.ExternalKey == external)))
        {
            record.SourceBindings.Add(new SourceBinding
            {
                Provider = provider,
                Scope = scope,
                ExternalKey = external,
                Title = seed.Title,
                FirstSeenOn = now,
                LastSeenOn = now,
            });
        }

        record.UpdatedOn = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (created)
            _logger.LogInformation("[Records] Made a record for {Title} ({Key}) before its transfer", seed.Title, key);

        var loaded = await LoadAsync(context, record.Id, cancellationToken).ConfigureAwait(false);
        return new EnsuredRecord(RecordMapping.ToEntity(loaded), created);
    }

    public async Task<StateChange> SetStateAsync(Guid recordId, GameState state, string? detail = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var record = await LoadAsync(context, recordId, cancellationToken, tracked: true).ConfigureAwait(false);

        if (record == null)
            return new StateChange(false, GameState.Catalog, state, "No such record.");

        var from = RecordMapping.StateOf(record);

        if (!GameStateTransitions.IsAllowed(from, state))
            return new StateChange(false, from, state, GameStateTransitions.Describe(from, state));

        Write(context, record, state, detail);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new StateChange(true, from, state);
    }

    public async Task RegisterInstallAsync(Guid recordId, InstallRegistration registration, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var record = await LoadAsync(context, recordId, cancellationToken, tracked: true).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("No such record.");

        var now = _time.GetUtcNow().UtcDateTime;

        RecordReconciler.ApplyBaseLayer(context, record, registration.Directory, registration.Version, null, now);

        var installation = record.Installation ?? NewInstallation(context, record, RecordMapping.StateOf(record));

        installation.InstallDirectory = registration.Directory;
        installation.InstalledVersion = registration.Version ?? installation.InstalledVersion;
        installation.InstalledOn = registration.InstalledOn ?? installation.InstalledOn ?? now;

        if (registration.ExecutablePath != null)
            installation.ExecutablePath = registration.ExecutablePath;

        installation.UpdatedOn = now;
        record.UpdatedOn = now;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetExecutableAsync(Guid recordId, string? executablePath, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var record = await LoadAsync(context, recordId, cancellationToken, tracked: true).ConfigureAwait(false);

        if (record == null)
            return;

        var installation = record.Installation ?? NewInstallation(context, record, RecordMapping.StateOf(record));

        installation.ExecutablePath = executablePath;
        installation.UpdatedOn = _time.GetUtcNow().UtcDateTime;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> SetBaseTreeHashAsync(Guid recordId, string root, string treeHash, CancellationToken cancellationToken = default)
        => store.SetBaseTreeHashAsync(recordId, root, treeHash, cancellationToken);

    public async Task SetOverlayLayerAsync(Guid recordId, string provider, OverlayLayerRecord? layer, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var record = await LoadAsync(context, recordId, cancellationToken, tracked: true).ConfigureAwait(false);

        if (record == null)
            return;

        var now = _time.GetUtcNow().UtcDateTime;
        var existing = record.Layers.FirstOrDefault(l => l.Kind == GameLayerKind.Overlay && l.Name == provider);

        if (layer == null)
        {
            if (existing != null)
            {
                context.GameLayers.Remove(existing);
                record.Layers.Remove(existing);
            }
        }
        else if (existing == null)
        {
            record.Layers.Add(new GameLayer
            {
                Kind = GameLayerKind.Overlay,
                Name = provider,
                Order = record.Layers.Count(l => l.Kind == GameLayerKind.Overlay) + 1,
                RootPath = layer.Root,
                Version = layer.Version,
                TreeHash = layer.TreeHash,
                HashedOn = layer.TreeHash == null ? null : now,
                CreatedOn = now,
                UpdatedOn = now,
            });
        }
        else
        {
            existing.RootPath = layer.Root;
            existing.Version = layer.Version;
            existing.TreeHash = layer.TreeHash;
            existing.HashedOn = layer.TreeHash == null ? null : now;
            existing.UpdatedOn = now;
        }

        record.UpdatedOn = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<GameState> RevertAsync(Guid recordId, bool deleteIfEmpty, GameState? restoreTo = null, string? detail = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var record = await LoadAsync(context, recordId, cancellationToken, tracked: true).ConfigureAwait(false);

        if (record == null)
            return GameState.Catalog;

        var hasBase = record.BaseLayer?.RootPath is { Length: > 0 };
        var serverOffers = record.SourceBindings.Any(b => b.Provider == SourceProviders.LapisServer);

        if (deleteIfEmpty && !hasBase && record.ServerEntries.Count == 0 && !serverOffers
            && record.SourceBindings.All(b => IsTransferSource(b.Provider))
            && !await context.LocalPlaySessions.AnyAsync(s => s.GameRecordId == recordId, cancellationToken).ConfigureAwait(false))
        {
            context.GameRecords.Remove(record);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("[Records] Removed {Title}'s record: its transfer never delivered anything", record.Title);

            return GameState.Catalog;
        }

        var target = restoreTo switch
        {
            GameState.Installed or GameState.Staged or GameState.Broken when hasBase => restoreTo.Value,
            GameState.Available when serverOffers && !hasBase => GameState.Available,
            _ => hasBase ? GameState.Staged : serverOffers ? GameState.Available : GameState.Catalog,
        };

        Write(context, record, target, detail);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return target;
    }

    public async Task<int> RecoverInterruptedAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken = default)
    {
        if (recordIds.Count == 0)
            return 0;

        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await context.GameInstallations
            .Where(i => recordIds.Contains(i.GameRecordId) && i.State == nameof(GameState.Transferring))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow().UtcDateTime;

        foreach (var row in rows)
        {
            row.State = nameof(GameState.Queued);
            row.StateDetail = "Interrupted: resume or discard it in Downloads.";
            row.UpdatedOn = now;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count;
    }

    private void Write(LapisRecordsContext context, GameRecord record, GameState state, string? detail)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var installation = record.Installation ?? NewInstallation(context, record, state);

        installation.State = state.ToString();
        installation.StateDetail = state is GameState.Staged or GameState.Broken or GameState.Queued ? Trim(detail) : null;
        installation.UpdatedOn = now;
        record.UpdatedOn = now;
    }

    private static string? Trim(string? detail) => string.IsNullOrWhiteSpace(detail) ? null : detail.Length <= 1024 ? detail : detail[..1024];

    private GameInstallation NewInstallation(LapisRecordsContext context, GameRecord record, GameState state)
    {
        var installation = new GameInstallation
        {
            GameRecordId = record.Id,
            State = state.ToString(),
            InstallDirectory = record.BaseLayer?.RootPath,
            InstalledVersion = record.BaseLayer?.Version,
            UpdatedOn = _time.GetUtcNow().UtcDateTime,
        };

        record.Installation = installation;
        context.GameInstallations.Add(installation);

        return installation;
    }

    private static async Task<GameRecord?> LoadAsync(LapisRecordsContext context, Guid id, CancellationToken cancellationToken, bool tracked = false)
    {
        var query = GameRecordStore.WithChildren(context.GameRecords).AsSplitQuery();

        return await (tracked ? query : query.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary><see cref="IPlayTracker"/> over records.db's local play sessions.</summary>
public sealed class RecordPlayTracker(GameRecordStore store) : IPlayTracker
{
    public Task<Guid?> StartAsync(Guid recordId, string? deviceId, CancellationToken cancellationToken = default)
        => store.StartLocalPlaySessionAsync(recordId, deviceId, cancellationToken: cancellationToken);

    public async Task EndAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => await store.EndLocalPlaySessionAsync(sessionId, cancellationToken: cancellationToken).ConfigureAwait(false);

    public async Task<DateTime?> LastEndedAsync(Guid recordId, CancellationToken cancellationToken = default)
        => (await store.ListLocalPlaySessionsAsync(recordId, cancellationToken).ConfigureAwait(false)).Where(s => s.EndedOn != null).Select(s => s.EndedOn).Max();
}

/// <summary><see cref="ISaveLineageStore"/> over records.db's <c>SaveLineage</c> table: append-only.</summary>
public sealed class SaveLineageStore(IDbContextFactory<LapisRecordsContext> contexts, GameRecordStore store, TimeProvider? time = null) : ISaveLineageStore
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<SaveLineageEntry?> HeadAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        await store.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var row = await context.SaveLineage.AsNoTracking()
            .Where(r => r.GameRecordId == recordId)
            .OrderByDescending(r => r.RecordedOn)
            .ThenByDescending(r => r.SavedOn)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return row == null ? null : ToEntry(row);
    }

    public async Task<IReadOnlyList<SaveLineageEntry>> ListAsync(Guid recordId, int max = 50, CancellationToken cancellationToken = default)
    {
        await store.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await context.SaveLineage.AsNoTracking()
            .Where(r => r.GameRecordId == recordId)
            .OrderByDescending(r => r.RecordedOn)
            .ThenByDescending(r => r.SavedOn)
            .Take(Math.Max(1, max))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows.Select(ToEntry).ToList();
    }

    public async Task<bool> AppendAsync(Guid recordId, SaveLineageEntry entry, string? note = null, CancellationToken cancellationToken = default)
    {
        await store.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var head = await context.SaveLineage.AsNoTracking()
            .Where(r => r.GameRecordId == recordId)
            .OrderByDescending(r => r.RecordedOn).ThenByDescending(r => r.SavedOn)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (head != null && head.SaveId == entry.SaveId && head.Provider == entry.Provider)
            return false;

        if (!await context.GameRecords.AnyAsync(r => r.Id == recordId, cancellationToken).ConfigureAwait(false))
            return false;

        context.SaveLineage.Add(new SaveLineageRow
        {
            GameRecordId = recordId,
            Provider = entry.Provider,
            SaveId = entry.SaveId,
            ParentSaveId = entry.ParentSaveId,
            DeviceId = entry.DeviceId,
            SavedOn = entry.SavedOn,
            RecordedOn = _time.GetUtcNow().UtcDateTime,
            Note = note,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static SaveLineageEntry ToEntry(SaveLineageRow row) => new(row.Provider, row.SaveId, row.ParentSaveId, row.DeviceId, row.SavedOn);
}

/// <summary><see cref="ISavePathSource"/>: a record's merged save paths in records.db.</summary>
public sealed class RecordSavePathSource(IDbContextFactory<LapisRecordsContext> contexts) : ISavePathSource
{
    public async Task<IReadOnlyList<SavePathSpec>> GetAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await context.GameSavePaths.AsNoTracking().Where(p => p.GameRecordId == recordId).ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows.Select(p => new SavePathSpec(p.Path, p.Type.ToString(), p.WorkingDirectory, p.IsRegex, p.Platforms)).ToList();
    }
}
