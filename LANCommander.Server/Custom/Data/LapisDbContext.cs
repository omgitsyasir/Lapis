using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LANCommander.Server.Custom.Data;

/// <summary>
/// The Lapis server's own data: tables prefixed <c>Lapis_</c>, migrations in <c>Custom/Data/Migrations</c>
/// and their own history table, so upstream's <c>DatabaseContext</c> and migrations are never touched.
/// </summary>
/// <remarks>
/// EF Core finds migrations by context type, so each engine has a derived context
/// (<see cref="LapisSqliteDbContext"/>, ...) with its own migrations and snapshot. Foreign keys to
/// upstream's <c>Games</c>, <c>Users</c>, <c>GameSaves</c> and <c>PlaySessions</c> go through stub entities excluded from migrations.
/// </remarks>
public abstract class LapisDbContext(DbContextOptions options) : DbContext(options)
{
    public const string TablePrefix = "Lapis_";
    public const string HistoryTable = "__EFMigrationsHistory_Lapis";

    public DbSet<GameAchievement> GameAchievements => Set<GameAchievement>();
    public DbSet<UserAchievement> UserAchievements => Set<UserAchievement>();
    public DbSet<UserAchievementProgress> UserAchievementProgress => Set<UserAchievementProgress>();
    public DbSet<BridgeProfile> BridgeProfiles => Set<BridgeProfile>();
    public DbSet<LapisSetting> Settings => Set<LapisSetting>();
    public DbSet<ClientDevice> ClientDevices => Set<ClientDevice>();
    public DbSet<SaveMetadata> SaveMetadata => Set<SaveMetadata>();
    public DbSet<PlaySessionDevice> PlaySessionDevices => Set<PlaySessionDevice>();
    public DbSet<GameConfigPath> GameConfigPaths => Set<GameConfigPath>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Always UTC: PostgreSQL requires it, and launchers are sent UTC
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Upstream tables, referenced only for foreign keys; their schema belongs to upstream's migrations
        builder.Entity<UpstreamGame>(e =>
        {
            e.ToTable("Games", t => t.ExcludeFromMigrations());
            e.HasKey(g => g.Id);
        });

        builder.Entity<UpstreamUser>(e =>
        {
            e.ToTable("Users", t => t.ExcludeFromMigrations());
            e.HasKey(u => u.Id);
        });

        builder.Entity<UpstreamGameSave>(e =>
        {
            e.ToTable("GameSaves", t => t.ExcludeFromMigrations());
            e.HasKey(s => s.Id);
        });

        builder.Entity<UpstreamPlaySession>(e =>
        {
            e.ToTable("PlaySessions", t => t.ExcludeFromMigrations());
            e.HasKey(s => s.Id);
        });

        builder.Entity<GameAchievement>(e =>
        {
            e.ToTable(TablePrefix + "GameAchievements");
            e.HasKey(a => a.Id);
            e.Property(a => a.ApiName).HasMaxLength(191).IsRequired();
            e.Property(a => a.DisplayName).HasMaxLength(256).IsRequired();
            e.Property(a => a.Description).HasMaxLength(2048);
            e.Property(a => a.IconMimeType).HasMaxLength(255);
            e.Property(a => a.IconSourceUrl).HasMaxLength(2048);
            e.Property(a => a.IconGraySourceUrl).HasMaxLength(2048);
            e.Property(a => a.Source).HasMaxLength(32);
            e.HasIndex(a => new { a.GameId, a.ApiName }).IsUnique();
            e.HasOne<UpstreamGame>().WithMany().HasForeignKey(a => a.GameId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserAchievement>(e =>
        {
            e.ToTable(TablePrefix + "UserAchievements");
            e.HasKey(u => u.Id);
            e.HasIndex(u => new { u.UserId, u.GameAchievementId }).IsUnique();
            e.HasOne(u => u.GameAchievement).WithMany(a => a.Unlocks).HasForeignKey(u => u.GameAchievementId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UpstreamUser>().WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserAchievementProgress>(e =>
        {
            e.ToTable(TablePrefix + "UserAchievementProgress");
            e.HasKey(p => p.Id);
            e.HasIndex(p => new { p.UserId, p.GameAchievementId }).IsUnique();
            e.HasOne(p => p.GameAchievement).WithMany(a => a.Progress).HasForeignKey(p => p.GameAchievementId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UpstreamUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BridgeProfile>(e =>
        {
            e.ToTable(TablePrefix + "BridgeProfiles");
            e.HasKey(p => p.Id);
            e.Property(p => p.Transport).HasConversion<string>().HasMaxLength(32);
            e.Property(p => p.EndpointName).HasMaxLength(512);
            e.Property(p => p.FieldMappingsJson).IsRequired();
            e.Property(p => p.EnvironmentVariablesJson).IsRequired();
            e.Property(p => p.BridgesJson).IsRequired();
            e.HasIndex(p => p.GameId);
            e.HasOne<UpstreamGame>().WithMany().HasForeignKey(p => p.GameId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<LapisSetting>(e =>
        {
            e.ToTable(TablePrefix + "Settings");
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(128);
        });

        builder.Entity<ClientDevice>(e =>
        {
            e.ToTable(TablePrefix + "ClientDevices");
            e.HasKey(d => d.Id);
            e.Property(d => d.Name).HasMaxLength(128).IsRequired();
            e.Property(d => d.Os).HasMaxLength(128);
            e.Property(d => d.LauncherVersion).HasMaxLength(64);
            e.HasIndex(d => new { d.UserId, d.DeviceId }).IsUnique();
            e.HasOne<UpstreamUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SaveMetadata>(e =>
        {
            e.ToTable(TablePrefix + "SaveMetadata");
            e.HasKey(m => m.GameSaveId);
            e.Property(m => m.GameSaveId).ValueGeneratedNever();
            e.HasIndex(m => m.ParentSaveId);
            e.HasOne<UpstreamGameSave>().WithOne().HasForeignKey<SaveMetadata>(m => m.GameSaveId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UpstreamGameSave>().WithMany().HasForeignKey(m => m.ParentSaveId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(m => m.ClientDevice).WithMany().HasForeignKey(m => m.ClientDeviceId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<PlaySessionDevice>(e =>
        {
            e.ToTable(TablePrefix + "PlaySessionDevices");
            e.HasKey(p => p.PlaySessionId);
            e.Property(p => p.PlaySessionId).ValueGeneratedNever();
            e.HasOne<UpstreamPlaySession>().WithOne().HasForeignKey<PlaySessionDevice>(p => p.PlaySessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.ClientDevice).WithMany().HasForeignKey(p => p.ClientDeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<GameConfigPath>(e =>
        {
            e.ToTable(TablePrefix + "GameConfigPaths");
            e.HasKey(p => p.Id);
            e.Property(p => p.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(p => p.Path).HasMaxLength(1024).IsRequired();
            e.Property(p => p.WorkingDirectory).HasMaxLength(1024);
            e.Property(p => p.Description).HasMaxLength(512);
            e.Property(p => p.Source).HasMaxLength(64).IsRequired();
            e.HasIndex(p => p.GameId);
            e.HasOne<UpstreamGame>().WithMany().HasForeignKey(p => p.GameId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Stand-in for upstream's <c>Games</c> table, for foreign keys only.</summary>
    internal sealed class UpstreamGame
    {
        public Guid Id { get; set; }
    }

    /// <summary>Stand-in for upstream's <c>Users</c> table, for foreign keys only.</summary>
    internal sealed class UpstreamUser
    {
        public Guid Id { get; set; }
    }

    /// <summary>Stand-in for upstream's <c>GameSaves</c> table, for foreign keys only.</summary>
    internal sealed class UpstreamGameSave
    {
        public Guid Id { get; set; }
    }

    /// <summary>Stand-in for upstream's <c>PlaySessions</c> table, for foreign keys only.</summary>
    internal sealed class UpstreamPlaySession
    {
        public Guid Id { get; set; }
    }

    internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public sealed class LapisSqliteDbContext(DbContextOptions<LapisSqliteDbContext> options) : LapisDbContext(options);

public sealed class LapisMySqlDbContext(DbContextOptions<LapisMySqlDbContext> options) : LapisDbContext(options);

public sealed class LapisPostgreSqlDbContext(DbContextOptions<LapisPostgreSqlDbContext> options) : LapisDbContext(options);
