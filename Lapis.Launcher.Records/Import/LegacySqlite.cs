using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Lapis.Launcher.Records.Import;

/// <summary>
/// Reads a retired SQLite file (LANCommander.db, lapis.db) without its old EF model: whole tables as rows of
/// column → value, tolerating tables and columns an older file doesn't have.
/// </summary>
internal sealed class LegacySqlite(SqliteConnection connection)
{
    public static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        }.ToString());

        connection.Open();
        return connection;
    }

    public bool HasTable(string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", table);
        return command.ExecuteScalar() != null;
    }

    public List<Row> Rows(string table)
    {
        var rows = new List<Row>();

        if (!HasTable(table))
            return rows;

        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < reader.FieldCount; i++)
                values[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);

            rows.Add(new Row(values));
        }

        return rows;
    }

    internal sealed class Row(Dictionary<string, object?> values)
    {
        public object? this[string column] => values.TryGetValue(column, out var value) ? value : null;

        public string? String(string column) => this[column] switch
        {
            null => null,
            string s => s,
            var v => Convert.ToString(v, CultureInfo.InvariantCulture),
        };

        public Guid? Guid(string column)
            => this[column] switch
            {
                byte[] bytes when bytes.Length == 16 => new Guid(bytes),
                var v when System.Guid.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out var g) && g != System.Guid.Empty => g,
                _ => null,
            };

        public bool Bool(string column, bool fallback = false)
            => this[column] switch
            {
                null => fallback,
                long l => l != 0,
                int i => i != 0,
                string s => s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase),
                _ => fallback,
            };

        public int Int(string column, int fallback = 0)
            => this[column] switch
            {
                null => fallback,
                long l => (int)l,
                int i => i,
                string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
                _ => fallback,
            };

        /// <summary>EF wrote dates without a kind; Lapis has always read them as UTC.</summary>
        public DateTime? Date(string column)
            => String(column) is { Length: > 0 } text
               && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
                ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
                : null;
    }
}
