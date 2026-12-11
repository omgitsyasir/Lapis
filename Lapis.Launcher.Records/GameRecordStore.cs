using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Records.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Records;

/// <summary>
/// Opens, migrates and reads <c>records.db</c>. Migrating also imports the retired <c>lapis.db</c> beside it
/// once (<see cref="LapisDbImporter"/>); <c>LANCommander.db</c> is imported by <see cref="LegacyDatabaseImporter"/>,
/// which needs the server it was a copy of.
/// </summary>
public sealed class GameRecordStore(IDbContextFactory<LapisRecordsContext> contexts, ILogger<GameRecordStore>? logger = null)
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly object _migrateGate = new();
    private Task? _migrated;

    /// <summary>
    /// Applies pending migrations once per store (later calls wait for the first; a failed attempt is retried). Before migrating an existing
    /// file it's copied with SQLite's online backup (which includes what's still in the WAL) to
    /// <c>Backups/records-pre-{migration}-{yyyyMMdd-HHmmss}.db</c> beside it; if the backup fails, nothing is
    /// migrated.
    /// </summary>
    public Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        lock (_migrateGate)
        {
            // A failed or cancelled attempt is tried again by the next caller
            if (_migrated is { IsFaulted: true } or { IsCanceled: true })
                _migrated = null;

            return _migrated ??= MigrateCoreAsync(cancellationToken);
        }
    }

    /// <summary>
    /// <see cref="MigrateAsync"/> for callers that can't await (the key/value store's first use): runs on the
    /// thread pool, so it never waits on the caller's synchronization context.
    /// </summary>
    public void EnsureMigrated() => Task.Run(() => MigrateAsync()).GetAwaiter().GetResult();

    /// <summary>The records.db file this store works on.</summary>
    public string DatabasePath
    {
        get
        {
            using var context = contexts.CreateDbContext();
            return new SqliteConnectionStringBuilder(context.Database.GetConnectionString()).DataSource;
        }
    }

    /// <summary>Whether migrations have finished in this process.</summary>
    public bool IsMigrated
    {
        get
        {
            lock (_migrateGate)
                return _migrated is { IsCompletedSuccessfully: true };
        }
    }

    private async Task MigrateCoreAsync(CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var path = new SqliteConnectionStringBuilder(context.Database.GetConnectionString()).DataSource;

        if (pending.Count > 0)
        {
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any();

            if (applied && !string.IsNullOrEmpty(path) && path != ":memory:" && File.Exists(path))
                Backup(path, pending[^1]);

            _logger.LogInformation("[Records] Applying {Count} migration(s) to {Path}", pending.Count, path);
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        if (path != ":memory:")
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(path) && path != ":memory:")
        {
            try
            {
                var connection = (SqliteConnection)context.Database.GetDbConnection();
                await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                LapisDbImporter.ImportOnce(connection, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, LapisDbImporter.FileName), _logger);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The old file stays; the next start tries again
                _logger.LogWarning(ex, "[Records] Couldn't import {File}", LapisDbImporter.FileName);
            }
        }
    }

    /// <summary>Copies the database at <paramref name="path"/> with SQLite's online backup. Returns the copy's path.</summary>
    internal string Backup(string path, string migration)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "Backups");
        var target = Path.Combine(folder, $"records-pre-{migration}-{DateTime.Now:yyyyMMdd-HHmmss}.db");

        Directory.CreateDirectory(folder);

        using (var source = new SqliteConnection(LapisRecordsContext.ConnectionString(path)))
        using (var destination = new SqliteConnection(LapisRecordsContext.ConnectionString(target)))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }

        SqliteConnection.ClearAllPools();
        _logger.LogInformation("[Records] Backed up {Path} to {Backup}", path, target);

        return target;
    }

    public async Task<GameRecord?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        return await WithChildren(context.GameRecords).AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    /// <summary>The record with this canonical id now, or that had it once (an alias).</summary>
    public async Task<GameRecord?> FindByCanonicalIdAsync(string canonicalId, CancellationToken cancellationToken = default)
    {
        if (!GameIdentity.TryParse(canonicalId, out var identity))
            return null;

        var value = identity.ToString();

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var id = await context.GameRecords.Where(r => r.CanonicalId == value).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken)
              ?? await context.GameIdentityAliases.Where(a => a.CanonicalId == value).Select(a => (Guid?)a.GameRecordId).FirstOrDefaultAsync(cancellationToken);

        return id == null ? null : await WithChildren(context.GameRecords).AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    public async Task<GameRecord?> FindByBindingAsync(string provider, string scope, string externalKey, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var id = await context.SourceBindings
            .Where(b => b.Provider == provider && b.Scope == scope && b.ExternalKey == externalKey)
            .Select(b => (Guid?)b.GameRecordId)
            .FirstOrDefaultAsync(cancellationToken);

        return id == null ? null : await WithChildren(context.GameRecords).AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    public async Task<List<GameRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var records = await WithChildren(context.GameRecords).AsNoTracking().AsSplitQuery().ToListAsync(cancellationToken);

        return records.OrderBy(r => r.SortTitle ?? r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Records the base layer's tree hash, if the base is still at <paramref name="rootPath"/>.</summary>
    public async Task<bool> SetBaseTreeHashAsync(Guid recordId, string rootPath, string treeHash, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var layer = await context.GameLayers.FirstOrDefaultAsync(l => l.GameRecordId == recordId && l.Kind == GameLayerKind.Base, cancellationToken);

        if (layer == null || !string.Equals(layer.RootPath, rootPath, StringComparison.Ordinal))
            return false;

        layer.TreeHash = treeHash;
        layer.HashedOn = DateTime.UtcNow;
        layer.UpdatedOn = layer.HashedOn.Value;

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Starts a play session the launcher runs itself. Returns its id, or null when there's no such record.</summary>
    public async Task<Guid?> StartLocalPlaySessionAsync(Guid recordId, string? deviceId, DateTime? startedOn = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        if (!await context.GameRecords.AnyAsync(r => r.Id == recordId, cancellationToken))
            return null;

        var session = new LocalPlaySession
        {
            GameRecordId = recordId,
            StartedOn = startedOn ?? DateTime.UtcNow,
            DeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId,
        };

        context.LocalPlaySessions.Add(session);
        await context.SaveChangesAsync(cancellationToken);

        return session.Id;
    }

    /// <summary>
    /// Ends a local play session (once: false when it's already ended or unknown) and adds it to its record's
    /// <see cref="GameRecord.ProgressionState"/>, the same sum adoption makes of ended sessions.
    /// </summary>
    public async Task<bool> EndLocalPlaySessionAsync(Guid sessionId, DateTime? endedOn = null, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var session = await context.LocalPlaySessions.FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);

        if (session == null || session.EndedOn != null)
            return false;

        var end = endedOn ?? DateTime.UtcNow;

        if (end < session.StartedOn)
            end = session.StartedOn;

        session.EndedOn = end;

        if (await context.GameRecords.FirstOrDefaultAsync(r => r.Id == session.GameRecordId, cancellationToken) is { } record)
        {
            var progression = record.ProgressionState ?? new ProgressionState();

            record.ProgressionState = progression with
            {
                FirstPlayedOn = progression.FirstPlayedOn is { } first && first < session.StartedOn ? first : session.StartedOn,
                LastPlayedOn = progression.LastPlayedOn is { } last && last > end ? last : end,
                PlaytimeSeconds = progression.PlaytimeSeconds + (long)(end - session.StartedOn).TotalSeconds,
                SessionCount = progression.SessionCount + 1,
            };
            record.UpdatedOn = DateTime.UtcNow;
        }

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>A record's local play sessions, newest first.</summary>
    public async Task<List<LocalPlaySession>> ListLocalPlaySessionsAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        return await context.LocalPlaySessions
            .AsNoTracking()
            .Where(s => s.GameRecordId == recordId)
            .OrderByDescending(s => s.StartedOn)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Sets how a record's saves sync (null for the default). False when there's no such record.</summary>
    public async Task<bool> SetSaveSyncPolicyAsync(Guid recordId, SaveSyncPolicy? policy, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var record = await context.GameRecords.FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        if (record == null)
            return false;

        record.SaveSyncPolicy = policy;

        if (context.ChangeTracker.HasChanges())
        {
            record.UpdatedOn = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public static IQueryable<GameRecord> WithChildren(IQueryable<GameRecord> records)
        => records
            .Include(r => r.Aliases)
            .Include(r => r.SourceBindings)
            .Include(r => r.Layers)
            .Include(r => r.SavePaths)
            .Include(r => r.ConfigPaths)
            .Include(r => r.Metadata)
            .Include(r => r.Installation)
            .Include(r => r.Artwork)
            .Include(r => r.ServerEntries);
}
