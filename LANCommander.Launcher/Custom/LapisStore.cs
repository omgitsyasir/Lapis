using System;
using System.Collections.Generic;
using System.IO;
using LANCommander.SDK;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// Lapis's own small SQLite file (<c>lapis.db</c> in the Lapis data folder), beside the upstream
/// <c>LANCommander.db</c> rather than in it, so upstream migrations never see Lapis tables. Holds what
/// the launcher keeps between runs for Lapis features: a key/value table (server capabilities, the
/// signed-in user, bridge profiles and their local override, achievement lists) and the queue of
/// achievement unlocks waiting for the server.
/// </summary>
public sealed class LapisStore
{
    private readonly string _connectionString;
    private readonly ILogger<LapisStore>? _logger;
    private readonly object _gate = new();
    private bool _initialized;

    public LapisStore(ILogger<LapisStore>? logger = null)
        : this(System.IO.Path.Combine(AppPaths.GetConfigDirectory(), "lapis.db"), logger)
    {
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

    private SqliteConnection Open()
    {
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
                """;
            command.ExecuteNonQuery();

            _initialized = true;
            _logger?.LogDebug("Lapis store ready at {Path}", Path);
        }
    }
}

/// <summary>An achievement unlock the server hasn't confirmed yet.</summary>
public sealed record PendingUnlock(Guid UserId, Guid GameId, string ApiName, DateTime UnlockedAt);
