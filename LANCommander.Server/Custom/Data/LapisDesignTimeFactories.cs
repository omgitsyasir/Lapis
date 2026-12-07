using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LANCommander.Server.Custom.Data;

// Used only by `dotnet ef migrations add` (see Custom/Data/README.md); no database is contacted.

internal sealed class LapisSqliteDesignTimeFactory : IDesignTimeDbContextFactory<LapisSqliteDbContext>
{
    public LapisSqliteDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<LapisSqliteDbContext>()
            .UseSqlite("Data Source=:memory:", o => o.MigrationsHistoryTable(LapisDbContext.HistoryTable))
            .Options);
}

internal sealed class LapisMySqlDesignTimeFactory : IDesignTimeDbContextFactory<LapisMySqlDbContext>
{
    public LapisMySqlDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<LapisMySqlDbContext>()
            .UseMySql("Server=design-time", new MySqlServerVersion(new Version(8, 0, 36)), o => o.MigrationsHistoryTable(LapisDbContext.HistoryTable))
            .Options);
}

internal sealed class LapisPostgreSqlDesignTimeFactory : IDesignTimeDbContextFactory<LapisPostgreSqlDbContext>
{
    public LapisPostgreSqlDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<LapisPostgreSqlDbContext>()
            .UseNpgsql("Host=design-time", o => o.MigrationsHistoryTable(LapisDbContext.HistoryTable))
            .Options);
}
