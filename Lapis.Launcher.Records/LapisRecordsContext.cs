using System.Text.Json;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Records.Models;
using Lapis.SDK;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lapis.Launcher.Records;

/// <summary>
/// <c>records.db</c>: the launcher's only database. Game records and everything about them (metadata, artwork,
/// install state, play sessions, what each server says), the key/value state, achievement queues and server
/// profiles once kept in <c>lapis.db</c>, and transfer jobs. Guids are written only through EF (uppercase text),
/// except the <c>Lapis_</c> state tables, which keep <c>lapis.db</c>'s text columns; dates are stored and read
/// as UTC; enums as their names; profiles as JSON.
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
    public DbSet<GameMetadataEntry> GameMetadata => Set<GameMetadataEntry>();
    public DbSet<GameArtwork> GameArtwork => Set<GameArtwork>();
    public DbSet<GameInstallation> GameInstallations => Set<GameInstallation>();
    public DbSet<ServerCatalogEntry> ServerCatalogEntries => Set<ServerCatalogEntry>();
    public DbSet<ServerTool> ServerTools => Set<ServerTool>();
    public DbSet<GameToolInstall> GameToolInstalls => Set<GameToolInstall>();
    public DbSet<TransferJobEntry> TransferJobs => Set<TransferJobEntry>();
    public DbSet<SaveLineageRow> SaveLineage => Set<SaveLineageRow>();
    public DbSet<KeyValueEntry> KeyValues => Set<KeyValueEntry>();
    public DbSet<InstalledExtensionEntry> Extensions => Set<InstalledExtensionEntry>();
    public DbSet<ExtensionApprovalEntry> ExtensionApprovals => Set<ExtensionApprovalEntry>();
    public DbSet<TrustedPublisherEntry> TrustedPublishers => Set<TrustedPublisherEntry>();
    public DbSet<PendingUnlockEntry> PendingUnlocks => Set<PendingUnlockEntry>();
    public DbSet<AchievementProgressEntry> AchievementProgress => Set<AchievementProgressEntry>();
    public DbSet<ServerProfileEntry> ServerProfiles => Set<ServerProfileEntry>();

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
            record.HasOne(r => r.Metadata).WithOne(m => m.GameRecord).HasForeignKey<GameMetadataEntry>(m => m.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasOne(r => r.Installation).WithOne(i => i.GameRecord).HasForeignKey<GameInstallation>(i => i.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.Artwork).WithOne(a => a.GameRecord).HasForeignKey(a => a.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            record.HasMany(r => r.ServerEntries).WithOne(e => e.GameRecord).HasForeignKey(e => e.GameRecordId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<GameMetadataEntry>(metadata =>
        {
            metadata.Property(m => m.Taxonomy).HasConversion(JsonRequired<GameTaxonomy>(), JsonComparer<GameTaxonomy>()!);
            metadata.Property(m => m.Protection).HasConversion(Json<ProtectionProfile>(), JsonComparer<ProtectionProfile>());
        });

        builder.Entity<GameArtwork>(artwork =>
        {
            artwork.HasIndex(a => new { a.GameRecordId, a.Kind });
            artwork.HasIndex(a => new { a.GameRecordId, a.ServerMediaId }).IsUnique().HasFilter("\"ServerMediaId\" IS NOT NULL");
        });

        builder.Entity<ServerCatalogEntry>(entry =>
        {
            entry.HasIndex(e => new { e.ServerKey, e.ServerGameId }).IsUnique();
            entry.HasIndex(e => e.GameRecordId);
            entry.Property(e => e.ExternalIds).HasConversion(JsonList<ExternalIdEntry>(), JsonListComparer<ExternalIdEntry>());
            entry.Property(e => e.Redistributables).HasConversion(JsonList<NamedRef>(), JsonListComparer<NamedRef>());
        });

        builder.Entity<ServerTool>(tool =>
        {
            tool.HasIndex(t => new { t.ServerKey, t.ToolId }).IsUnique();
            tool.Property(t => t.GameIds).HasConversion(JsonList<Guid>(), JsonListComparer<Guid>());
        });

        builder.Entity<GameToolInstall>().HasIndex(t => new { t.ServerKey, t.ServerGameId, t.ToolId }).IsUnique();

        builder.Entity<TransferJobEntry>(job =>
        {
            job.HasIndex(j => j.CreatedOn);
            job.HasIndex(j => j.GameRecordId);
            job.Property(j => j.Steps).HasConversion(JsonList<Lapis.Launcher.Core.Acquisition.TransferStep>(), JsonListComparer<Lapis.Launcher.Core.Acquisition.TransferStep>());
            job.Property(j => j.LogTail).HasConversion(JsonList<string>(), JsonListComparer<string>());
            job.Property(j => j.Error).HasConversion(Json<Lapis.Launcher.Core.Acquisition.TransferError>(), JsonComparer<Lapis.Launcher.Core.Acquisition.TransferError>());
        });

        builder.Entity<SaveLineageRow>(row =>
        {
            row.HasOne<GameRecord>().WithMany().HasForeignKey(r => r.GameRecordId).OnDelete(DeleteBehavior.Cascade);
            row.HasIndex(r => new { r.GameRecordId, r.RecordedOn });
        });

        // lapis.db's tables, as they were
        builder.Entity<KeyValueEntry>();
        builder.Entity<PendingUnlockEntry>().HasKey(u => new { u.UserId, u.GameId, u.ApiName });
        builder.Entity<AchievementProgressEntry>(progress =>
        {
            progress.HasKey(p => new { p.UserId, p.GameId, p.ApiName });
            progress.Property(p => p.CurrentProgress).HasDefaultValue(0);
            progress.Property(p => p.MaxProgress).HasDefaultValue(0);
            progress.Property(p => p.Pending).HasDefaultValue(0);
        });
        builder.Entity<ServerProfileEntry>().HasIndex(p => p.ServerKey).IsUnique().HasDatabaseName("IX_Lapis_ServerProfiles_ServerKey");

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
            session.HasIndex(s => s.ServerSessionId).IsUnique().HasFilter("\"ServerSessionId\" IS NOT NULL");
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

    private static ValueConverter<T, string> JsonRequired<T>() where T : class, new()
        => new(v => JsonSerializer.Serialize(v, JsonOptions), v => JsonSerializer.Deserialize<T>(v, JsonOptions) ?? new T());

    private static ValueConverter<IReadOnlyList<T>, string> JsonList<T>()
        => new(v => JsonSerializer.Serialize(v ?? Array.Empty<T>(), JsonOptions), v => JsonSerializer.Deserialize<List<T>>(v, JsonOptions) ?? new List<T>());

    private static ValueComparer<IReadOnlyList<T>> JsonListComparer<T>()
        => new(
            (a, b) => JsonSerializer.Serialize(a, JsonOptions) == JsonSerializer.Serialize(b, JsonOptions),
            v => JsonSerializer.Serialize(v, JsonOptions).GetHashCode(),
            v => JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(v, JsonOptions), JsonOptions)!);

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
