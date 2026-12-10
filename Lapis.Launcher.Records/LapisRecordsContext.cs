using System.Text.Json;
using Lapis.Launcher.Records.Models;
using Lapis.SDK;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lapis.Launcher.Records;

/// <summary>
/// <c>records.db</c>: Lapis's game records, apart from the upstream <c>LANCommander.db</c> (which stays a copy
/// of the server's data and is never given Lapis tables). Guids are written only through EF (uppercase text);
/// dates are stored and read as UTC; enums as their names; profiles as JSON.
/// </summary>
public class LapisRecordsContext : DbContext
{
    public const string FileName = "records.db";

    public LapisRecordsContext(DbContextOptions<LapisRecordsContext> options) : base(options)
    {
    }

    public DbSet<GameRecord> GameRecords => Set<GameRecord>();
    public DbSet<GameIdentityAlias> GameIdentityAliases => Set<GameIdentityAlias>();
    public DbSet<SourceBinding> SourceBindings => Set<SourceBinding>();
    public DbSet<GameLayer> GameLayers => Set<GameLayer>();
    public DbSet<GameSavePath> GameSavePaths => Set<GameSavePath>();
    public DbSet<GameConfigPath> GameConfigPaths => Set<GameConfigPath>();
    public DbSet<LocalPlaySession> LocalPlaySessions => Set<LocalPlaySession>();

    /// <summary>The default file, in the Lapis data folder.</summary>
    public static string DefaultPath => AppPaths.GetConfigPath(FileName);

    /// <summary>
    /// A private-cache connection string (shared cache doesn't mix with WAL) for <paramref name="path"/>.
    /// </summary>
    public static string ConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        Pooling = true,
    }.ToString();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<GameRecord>(record =>
        {
            record.HasIndex(r => r.CanonicalId).IsUnique();
            record.Property(r => r.MultiplayerProfile).HasConversion(Json<MultiplayerProfile>(), JsonComparer<MultiplayerProfile>());
            record.Property(r => r.ProgressionState).HasConversion(Json<ProgressionState>(), JsonComparer<ProgressionState>());
            record.Property(r => r.LegacyImportProfile).HasConversion(Json<LegacyImportProfile>(), JsonComparer<LegacyImportProfile>());
            record.Property(r => r.SaveSyncPolicy).HasConversion(Json<SaveSyncPolicy>(), JsonComparer<SaveSyncPolicy>());

            record.HasMany(r => r.Aliases).WithOne(a => a.GameRecord).HasForeignKey(a => a.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.SourceBindings).WithOne(b => b.GameRecord).HasForeignKey(b => b.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.Layers).WithOne(l => l.GameRecord).HasForeignKey(l => l.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.SavePaths).WithOne(p => p.GameRecord).HasForeignKey(p => p.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.ConfigPaths).WithOne(p => p.GameRecord).HasForeignKey(p => p.GameRecordId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<GameIdentityAlias>().HasIndex(a => a.CanonicalId).IsUnique();

        builder.Entity<SourceBinding>().HasIndex(b => new { b.Provider, b.Scope, b.ExternalKey }).IsUnique();
        builder.Entity<SourceBinding>().HasIndex(b => b.GameRecordId);

        builder.Entity<GameLayer>(layer =>
        {
            layer.Property(l => l.Kind).HasConversion<string>().HasMaxLength(16);
            layer.HasIndex(l => new { l.GameRecordId, l.Name }).IsUnique();
            // One base layer per record
            layer.HasIndex(l => l.GameRecordId).IsUnique().HasFilter("\"Kind\" = 'Base'").HasDatabaseName("IX_GameLayers_GameRecordId_Base");
        });

        builder.Entity<GameSavePath>().Property(p => p.Type).HasConversion<string>().HasMaxLength(16);
        builder.Entity<GameSavePath>().HasIndex(p => new { p.GameRecordId, p.Source });
        builder.Entity<GameConfigPath>().Property(p => p.Type).HasConversion<string>().HasMaxLength(16);
        builder.Entity<GameConfigPath>().HasIndex(p => new { p.GameRecordId, p.Source });

        builder.Entity<LocalPlaySession>(session =>
        {
            session.HasOne<GameRecord>().WithMany().HasForeignKey(s => s.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            session.HasIndex(s => new { s.GameRecordId, s.StartedOn });
        });

        // SQLite keeps no DateTimeKind: everything is written as UTC and read back as UTC
        var utc = new ValueConverter<DateTime, DateTime>(v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        var utcNullable = new ValueConverter<DateTime?, DateTime?>(
            v => v == null ? null : v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime(),
            v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));

        foreach (var entity in builder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType == typeof(DateTime))
                    property.SetValueConverter(utc);
                else if (property.ClrType == typeof(DateTime?))
                    property.SetValueConverter(utcNullable);
            }
        }
    }

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static ValueConverter<T?, string?> Json<T>() where T : class
        => new(v => v == null ? null : JsonSerializer.Serialize(v, JsonOptions), v => v == null ? null : JsonSerializer.Deserialize<T>(v, JsonOptions));

    private static ValueComparer<T?> JsonComparer<T>() where T : class
        => new(
            (a, b) => JsonSerializer.Serialize(a, JsonOptions) == JsonSerializer.Serialize(b, JsonOptions),
            v => v == null ? 0 : JsonSerializer.Serialize(v, JsonOptions).GetHashCode(),
            v => v == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonOptions), JsonOptions));
}

/// <summary>For <c>dotnet ef migrations add</c>: a context on a throwaway file.</summary>
public sealed class LapisRecordsDesignTimeFactory : IDesignTimeDbContextFactory<LapisRecordsContext>
{
    public LapisRecordsContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<LapisRecordsContext>()
            .UseSqlite(LapisRecordsContext.ConnectionString(Path.Combine(Path.GetTempPath(), "lapis-records-design.db")))
            .Options);
}
