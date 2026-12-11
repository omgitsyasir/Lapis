using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Records.Import;

/// <summary>
/// Copies the retired <c>lapis.db</c> (key/value state, pending unlocks, achievement progress, server profiles)
/// into records.db's tables of the same names, once: rows already there win, the file is only read, and a
/// finished copy is marked (<see cref="MarkerKey"/>) so it never runs again.
/// </summary>
public static class LapisDbImporter
{
    public const string FileName = "lapis.db";
    public const string MarkerKey = "migration:lapis.db";

    private static readonly string[] Tables = ["Lapis_KeyValues", "Lapis_PendingUnlocks", "Lapis_AchievementProgress", "Lapis_ServerProfiles"];

    /// <summary>Imports <paramref name="lapisDbPath"/> into the open records.db <paramref name="records"/>. Returns rows copied, or -1 when there was nothing to do.</summary>
    public static int ImportOnce(SqliteConnection records, string lapisDbPath, ILogger? logger = null)
    {
        if (Marked(records) || !File.Exists(lapisDbPath))
            return -1;

        var copied = 0;

        using (var attach = records.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $path AS legacy";
            attach.Parameters.AddWithValue("$path", lapisDbPath);
            attach.ExecuteNonQuery();
        }

        try
        {
            using var transaction = records.BeginTransaction();

            foreach (var table in Tables)
            {
                var columns = Columns(records, "legacy", table);

                if (columns.Count == 0)
                    continue;

                // Only the columns both sides have (an older lapis.db may lack some)
                var shared = columns.Intersect(Columns(records, "main", table), StringComparer.OrdinalIgnoreCase).Select(c => $"\"{c}\"").ToList();

                using var copy = records.CreateCommand();
                copy.Transaction = transaction;
                copy.CommandText = $"INSERT OR IGNORE INTO main.\"{table}\" ({string.Join(", ", shared)}) SELECT {string.Join(", ", shared)} FROM legacy.\"{table}\"";
                copied += copy.ExecuteNonQuery();
            }

            using (var mark = records.CreateCommand())
            {
                mark.Transaction = transaction;
                mark.CommandText = "INSERT OR REPLACE INTO Lapis_KeyValues (Key, Value, UpdatedOn) VALUES ($key, $value, $now)";
                mark.Parameters.AddWithValue("$key", MarkerKey);
                mark.Parameters.AddWithValue("$value", copied.ToString(System.Globalization.CultureInfo.InvariantCulture));
                mark.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
                mark.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        finally
        {
            using var detach = records.CreateCommand();
            detach.CommandText = "DETACH DATABASE legacy";
            detach.ExecuteNonQuery();
        }

        logger?.LogInformation("[Records] Imported {Count} row(s) from {Path}", copied, lapisDbPath);
        return copied;
    }

    private static bool Marked(SqliteConnection records)
    {
        using var command = records.CreateCommand();
        command.CommandText = "SELECT 1 FROM Lapis_KeyValues WHERE Key = $key";
        command.Parameters.AddWithValue("$key", MarkerKey);
        return command.ExecuteScalar() != null;
    }

    private static List<string> Columns(SqliteConnection connection, string schema, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info($table, $schema)";
        command.Parameters.AddWithValue("$table", table);
        command.Parameters.AddWithValue("$schema", schema);

        var columns = new List<string>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
            columns.Add(reader.GetString(0));

        return columns;
    }
}
