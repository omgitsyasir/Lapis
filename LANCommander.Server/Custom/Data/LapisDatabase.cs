using System.Collections.Concurrent;
using LANCommander.Server.Data;
using LANCommander.Server.Settings.Enums;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Data;

/// <summary>
/// Creates the Lapis context for the engine and connection the server's own database uses
/// (<see cref="DatabaseContext.Provider"/>, <see cref="DatabaseContext.ConnectionString"/>), and applies
/// the Lapis migrations once, after upstream's, backing a SQLite database up first (<see cref="LapisDatabaseBackup"/>). Every caller goes through <see cref="CreateAsync"/>,
/// so the tables exist before they're used, even if the server's database was set up after start.
/// </summary>
public sealed class LapisDatabase(ILogger<LapisDatabase> logger)
{
    static readonly ConcurrentDictionary<string, ServerVersion> MySqlVersions = new();

    readonly SemaphoreSlim _gate = new(1, 1);
    string? _migratedFor;

    /// <summary>Whether the server's database is configured yet (it isn't during first-time setup).</summary>
    public static bool IsConfigured =>
        DatabaseContext.Provider != DatabaseProvider.Unknown && !string.IsNullOrWhiteSpace(DatabaseContext.ConnectionString);

    /// <summary>A Lapis context, its migrations applied.</summary>
    /// <exception cref="InvalidOperationException">The server's database isn't configured yet.</exception>
    public async Task<LapisDbContext> CreateAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken);

        return Create(DatabaseContext.Provider, DatabaseContext.ConnectionString);
    }

    /// <summary>Applies pending Lapis migrations, once per configured database.</summary>
    public async Task EnsureMigratedAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("The server's database isn't configured yet.");

        var key = $"{DatabaseContext.Provider}|{DatabaseContext.ConnectionString}";

        if (_migratedFor == key)
            return;

        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (_migratedFor == key)
                return;

            await using var context = Create(DatabaseContext.Provider, DatabaseContext.ConnectionString);

            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();

            if (pending.Count > 0)
            {
                // Never change a SQLite database without a copy to roll back to; a failed backup leaves
                // the database as it was, and the next use tries again
                if (DatabaseContext.Provider == DatabaseProvider.SQLite)
                {
                    var backup = await LapisDatabaseBackup.BackupAsync(DatabaseContext.ConnectionString, cancellationToken: cancellationToken);

                    if (backup != null)
                        logger.LogInformation("Backed up the database to {Backup} before the Lapis migrations", backup);
                }

                logger.LogInformation("Applying {Count} Lapis migration(s): {Migrations}", pending.Count, string.Join(", ", pending));

                await context.Database.MigrateAsync(cancellationToken);
            }

            _migratedFor = key;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The engine's context, configured like upstream's but with the Lapis history table.</summary>
    public static LapisDbContext Create(DatabaseProvider provider, string connectionString) => provider switch
    {
        DatabaseProvider.SQLite => new LapisSqliteDbContext(
            new DbContextOptionsBuilder<LapisSqliteDbContext>()
                .UseSqlite(connectionString, o => o.MigrationsHistoryTable(LapisDbContext.HistoryTable))
                .Options),

        DatabaseProvider.MySQL => new LapisMySqlDbContext(
            new DbContextOptionsBuilder<LapisMySqlDbContext>()
                .UseMySql(connectionString, MySqlVersions.GetOrAdd(connectionString, ServerVersion.AutoDetect), o => o
                    .MigrationsHistoryTable(LapisDbContext.HistoryTable)
                    .EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null))
                .Options),

        DatabaseProvider.PostgreSQL => new LapisPostgreSqlDbContext(
            new DbContextOptionsBuilder<LapisPostgreSqlDbContext>()
                .UseNpgsql(connectionString, o => o
                    .MigrationsHistoryTable(LapisDbContext.HistoryTable)
                    .EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null))
                .Options),

        _ => throw new InvalidOperationException($"Unknown database provider: {provider}"),
    };
}

/// <summary>Applies the Lapis migrations at startup, after upstream's have run in <c>Program</c>.</summary>
internal sealed class LapisDatabaseStartup(LapisDatabase database, ILogger<LapisDatabaseStartup> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!LapisDatabase.IsConfigured)
            return;

        try
        {
            await database.EnsureMigratedAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Lapis features fail soft; the server still starts, and the next use retries
            logger.LogError(ex, "Could not apply the Lapis database migrations");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
