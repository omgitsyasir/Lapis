using System;
using System.Collections.Generic;
using System.IO;
using Lapis.Custom.Contracts.Achievements;
using Lapis.SDK;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom;

/// <summary>
/// The launcher's key/value state and small queues, in <c>records.db</c>'s <c>Lapis_*</c> tables (created by its
/// EF migrations; the retired <c>lapis.db</c> is copied in once by <c>LapisDbImporter</c>): a key/value table (server
/// capabilities, the signed-in user, bridge profiles and their local override, achievement lists, settings) and the
/// queue of achievement unlocks waiting for the server, achievement progress (<c>Lapis_AchievementProgress</c>,
/// with what's still to send marked pending), and the servers the player has added (<c>Lapis_ServerProfiles</c>,
/// through <see cref="Servers.ServerProfileStore"/>). Plain SQL on these tables, as before: they keep text columns.
/// A store on a file of its own (tests) creates the tables itself.
/// </summary>
public sealed class LapisStore
{
    private readonly string _connectionString;
    private readonly ILogger<LapisStore>? _logger;
    private readonly object _gate = new();
    private bool _initialized;

    private readonly Action? _beforeFirstOpen;

    /// <summary>A store on records.db, which <paramref name="beforeFirstOpen"/> migrates (EF creates the tables).</summary>
    public LapisStore(string path, Action beforeFirstOpen, ILogger<LapisStore>? logger = null)
        : this(path, logger)
    {
        _beforeFirstOpen = beforeFirstOpen;
    }

    public LapisStore(string path, ILogger<LapisStore>? logger = null)
    {
        Path = path;
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();
    }

    public string Path { get; }

    public string? Get(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Lapis_KeyValues WHERE Key = $key";
        command.Parameters.AddWithValue("$key", key);

        return command.ExecuteScalar() as string;
    }

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>; null deletes it.</summary>
    public void Set(string key, string? value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();

        if (value == null)
        {
            command.CommandText = "DELETE FROM Lapis_KeyValues WHERE Key = $key";
        }
        else
        {
            command.CommandText = """
                INSERT INTO Lapis_KeyValues (Key, Value, UpdatedOn) VALUES ($key, $value, $now)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value, UpdatedOn = excluded.UpdatedOn
                """;
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        }

        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }

    /// <summary>Queues an unlock; a second unlock of the same achievement keeps the earlier time.</summary>
    public void EnqueueUnlock(PendingUnlock unlock)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Lapis_PendingUnlocks (UserId, GameId, ApiName, UnlockedAt) VALUES ($user, $game, $name, $at)
            ON CONFLICT(UserId, GameId, ApiName) DO UPDATE SET UnlockedAt = MIN(UnlockedAt, excluded.UnlockedAt)
            """;
        command.Parameters.AddWithValue("$user", unlock.UserId.ToString());
        command.Parameters.AddWithValue("$game", unlock.GameId.ToString());
        command.Parameters.AddWithValue("$name", unlock.ApiName);
        command.Parameters.AddWithValue("$at", unlock.UnlockedAt.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
    }

    public List<PendingUnlock> GetPendingUnlocks(Guid userId, Guid? gameId = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT GameId, ApiName, UnlockedAt FROM Lapis_PendingUnlocks WHERE UserId = $user"
            + (gameId.HasValue ? " AND GameId = $game" : "")
            + " ORDER BY UnlockedAt";
        command.Parameters.AddWithValue("$user", userId.ToString());

        if (gameId.HasValue)
            command.Parameters.AddWithValue("$game", gameId.Value.ToString());

        var result = new List<PendingUnlock>();

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            result.Add(new PendingUnlock(
                userId,
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        }

        return result;
    }

    public void RemovePendingUnlocks(Guid userId, Guid gameId, IEnumerable<string> apiNames)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        foreach (var apiName in apiNames)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Lapis_PendingUnlocks WHERE UserId = $user AND GameId = $game AND ApiName = $name";
            command.Parameters.AddWithValue("$user", userId.ToString());
            command.Parameters.AddWithValue("$game", gameId.ToString());
            command.Parameters.AddWithValue("$name", apiName);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Merges a progress report into the stored progress: it never goes back (see
    /// <see cref="AchievementProgressMath"/>), and <paramref name="schemaMax"/>, when known, is the
    /// maximum. A report that moves it forward (or names its maximum) marks it for sending. Returns what's
    /// stored now and whether the report changed it.
    /// </summary>
    public (AchievementProgressRecord Stored, bool Changed) MergeProgress(AchievementProgressRecord report, int schemaMax = 0)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);

        AchievementProgressRecord? existing = null;

        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = """
                SELECT CurrentProgress, MaxProgress, UpdatedAt, Pending FROM Lapis_AchievementProgress
                WHERE UserId = $user AND GameId = $game AND ApiName = $name
                """;
            AddKey(read, report.UserId, report.GameId, report.ApiName);

            using var reader = read.ExecuteReader();

            if (reader.Read())
                existing = report with
                {
                    CurrentProgress = reader.GetInt32(0),
                    MaxProgress = reader.GetInt32(1),
                    UpdatedAt = ParseTime(reader.GetString(2)),
                    Pending = reader.GetInt32(3) != 0,
                };
        }

        var max = AchievementProgressMath.MergeMax(schemaMax, existing?.MaxProgress ?? 0, report.MaxProgress);
        var current = AchievementProgressMath.MergeCurrent(existing?.CurrentProgress ?? 0, report.CurrentProgress, max);
        var changed = existing == null || current != existing.CurrentProgress || max != existing.MaxProgress;

        if (!changed)
        {
            transaction.Commit();
            return (existing!, false);
        }

        var stored = report with
        {
            CurrentProgress = current,
            MaxProgress = max,
            UpdatedAt = existing != null && current == existing.CurrentProgress ? existing.UpdatedAt : report.UpdatedAt.ToUniversalTime(),
            Pending = true,
        };

        using (var write = connection.CreateCommand())
        {
            write.Transaction = transaction;
            write.CommandText = """
                INSERT INTO Lapis_AchievementProgress (UserId, GameId, ApiName, CurrentProgress, MaxProgress, UpdatedAt, Pending)
                VALUES ($user, $game, $name, $current, $max, $at, 1)
                ON CONFLICT(UserId, GameId, ApiName) DO UPDATE SET
                    CurrentProgress = excluded.CurrentProgress, MaxProgress = excluded.MaxProgress,
                    UpdatedAt = excluded.UpdatedAt, Pending = 1
                """;
            AddKey(write, report.UserId, report.GameId, report.ApiName);
            write.Parameters.AddWithValue("$current", stored.CurrentProgress);
            write.Parameters.AddWithValue("$max", stored.MaxProgress);
            write.Parameters.AddWithValue("$at", stored.UpdatedAt.ToString("O"));
            write.ExecuteNonQuery();
        }

        transaction.Commit();

        return (stored, true);
    }

    /// <summary>The stored progress for a user's game, or every game; only what's waiting for the server with <paramref name="pendingOnly"/>.</summary>
    public List<AchievementProgressRecord> GetProgress(Guid userId, Guid? gameId = null, bool pendingOnly = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT GameId, ApiName, CurrentProgress, MaxProgress, UpdatedAt, Pending FROM Lapis_AchievementProgress WHERE UserId = $user"
            + (gameId.HasValue ? " AND GameId = $game" : "")
            + (pendingOnly ? " AND Pending = 1" : "")
            + " ORDER BY GameId, ApiName";
        command.Parameters.AddWithValue("$user", userId.ToString());

        if (gameId.HasValue)
            command.Parameters.AddWithValue("$game", gameId.Value.ToString());

        var result = new List<AchievementProgressRecord>();

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            result.Add(new AchievementProgressRecord(
                userId,
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                ParseTime(reader.GetString(4)),
                reader.GetInt32(5) != 0));
        }

        return result;
    }

    /// <summary>
    /// Marks sent progress as delivered, unless it moved on since it was read for sending (then it stays
    /// pending and goes with the next batch).
    /// </summary>
    public void MarkProgressSent(IEnumerable<AchievementProgressRecord> sent)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        foreach (var record in sent)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE Lapis_AchievementProgress SET Pending = 0
                WHERE UserId = $user AND GameId = $game AND ApiName = $name
                  AND CurrentProgress = $current AND MaxProgress = $max
                """;
            AddKey(command, record.UserId, record.GameId, record.ApiName);
            command.Parameters.AddWithValue("$current", record.CurrentProgress);
            command.Parameters.AddWithValue("$max", record.MaxProgress);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static void AddKey(SqliteCommand command, Guid userId, Guid gameId, string apiName)
    {
        command.Parameters.AddWithValue("$user", userId.ToString());
        command.Parameters.AddWithValue("$game", gameId.ToString());
        command.Parameters.AddWithValue("$name", apiName);
    }

    private static DateTime ParseTime(string value)
        => DateTime.Parse(value, null, System.Globalization.DateTimeStyles.RoundtripKind);

    /// <summary>An open connection with the schema in place, for Lapis stores that keep their own tables here.</summary>
    internal SqliteConnection OpenConnection() => Open();

    private SqliteConnection Open()
    {
        if (!_initialized && _beforeFirstOpen != null)
        {
            lock (_gate)
            {
                if (!_initialized)
                    _beforeFirstOpen();
            }
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        EnsureSchema(connection);

        return connection;
    }

    private void EnsureSchema(SqliteConnection connection)
    {
        if (_initialized)
            return;

        lock (_gate)
        {
            if (_initialized)
                return;

            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS Lapis_KeyValues (
                    Key TEXT NOT NULL PRIMARY KEY,
                    Value TEXT NOT NULL,
                    UpdatedOn TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Lapis_PendingUnlocks (
                    UserId TEXT NOT NULL,
                    GameId TEXT NOT NULL,
                    ApiName TEXT NOT NULL,
                    UnlockedAt TEXT NOT NULL,
                    PRIMARY KEY (UserId, GameId, ApiName));
                CREATE TABLE IF NOT EXISTS Lapis_AchievementProgress (
                    UserId TEXT NOT NULL,
                    GameId TEXT NOT NULL,
                    ApiName TEXT NOT NULL,
                    CurrentProgress INTEGER NOT NULL DEFAULT 0,
                    MaxProgress INTEGER NOT NULL DEFAULT 0,
                    UpdatedAt TEXT NOT NULL,
                    Pending INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (UserId, GameId, ApiName));
                CREATE TABLE IF NOT EXISTS Lapis_ServerProfiles (
                    Id TEXT NOT NULL PRIMARY KEY,
                    ServerKey TEXT NOT NULL,
                    DisplayName TEXT NOT NULL,
                    BaseUrl TEXT NOT NULL,
                    UserName TEXT NULL,
                    Token TEXT NULL,
                    ProxyHeaders TEXT NULL,
                    CreatedOn TEXT NOT NULL,
                    LastConnectedOn TEXT NULL);
                CREATE UNIQUE INDEX IF NOT EXISTS IX_Lapis_ServerProfiles_ServerKey ON Lapis_ServerProfiles (ServerKey);
                """;
            command.ExecuteNonQuery();

            _initialized = true;
            _logger?.LogDebug("Lapis store ready at {Path}", Path);
        }
    }
}

/// <summary>An achievement unlock the server hasn't confirmed yet.</summary>
public sealed record PendingUnlock(Guid UserId, Guid GameId, string ApiName, DateTime UnlockedAt);

/// <summary>Progress toward an achievement, as stored; <see cref="Pending"/> until the server has it.</summary>
public sealed record AchievementProgressRecord(
    Guid UserId,
    Guid GameId,
    string ApiName,
    int CurrentProgress,
    int MaxProgress,
    DateTime UpdatedAt,
    bool Pending = false);
