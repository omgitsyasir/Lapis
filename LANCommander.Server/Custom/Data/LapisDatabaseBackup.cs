using LANCommander.Custom.Contracts;
using LANCommander.SDK;
using Microsoft.Data.Sqlite;

namespace LANCommander.Server.Custom.Data;

/// <summary>
/// Copies a SQLite database aside before Lapis migrations change it, to
/// <c>Backups/pre-lapis-{LapisVersion}-{timestamp}.db</c> under the server's config folder (beside
/// upstream's own pre-migration backups). Uses SQLite's online backup, so a database open in WAL mode
/// is copied whole, uncommitted pages included.
/// </summary>
public static class LapisDatabaseBackup
{
    /// <summary>The folder backups go to: upstream's <c>Backups</c> config folder.</summary>
    public static string DefaultDirectory => AppPaths.GetConfigPath("Backups");

    /// <summary>The backup's file name for a version and time, e.g. <c>pre-lapis-0.1.0-20261207-153000.db</c>.</summary>
    public static string FileName(string lapisVersion, DateTime timestamp) =>
        $"pre-lapis-{lapisVersion}-{timestamp:yyyyMMdd-HHmmss}.db";

    /// <summary>
    /// Backs up the database a SQLite connection string points at.
    /// </summary>
    /// <returns>The backup's path, or <c>null</c> when there's nothing to back up (in-memory or not created yet).</returns>
    public static async Task<string?> BackupAsync(string connectionString, string? directory = null, DateTime? timestamp = null, CancellationToken cancellationToken = default)
    {
        var source = new SqliteConnectionStringBuilder(connectionString);

        if (string.IsNullOrWhiteSpace(source.DataSource)
            || source.DataSource == ":memory:"
            || source.Mode == SqliteOpenMode.Memory
            || !File.Exists(source.DataSource))
            return null;

        directory ??= DefaultDirectory;
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, FileName(LapisVersionInfo.Version, timestamp ?? DateTime.Now));

        // Two migrations inside one second would collide; never overwrite an earlier backup
        for (var i = 1; File.Exists(path); i++)
            path = Path.Combine(directory, Path.GetFileNameWithoutExtension(FileName(LapisVersionInfo.Version, timestamp ?? DateTime.Now)) + $"-{i}.db");

        var destination = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

        await using (var from = new SqliteConnection(connectionString))
        await using (var to = new SqliteConnection(destination))
        {
            await from.OpenAsync(cancellationToken);
            await to.OpenAsync(cancellationToken);

            from.BackupDatabase(to);
        }

        return path;
    }
}
