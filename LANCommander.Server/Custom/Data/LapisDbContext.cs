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
/// upstream's <c>Games</c> and <c>Users</c> go through stub entities excluded from migrations.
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

    internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

public sealed class LapisSqliteDbContext(DbContextOptions<LapisSqliteDbContext> options) : LapisDbContext(options);

public sealed class LapisMySqlDbContext(DbContextOptions<LapisMySqlDbContext> options) : LapisDbContext(options);

public sealed class LapisPostgreSqlDbContext(DbContextOptions<LapisPostgreSqlDbContext> options) : LapisDbContext(options);
