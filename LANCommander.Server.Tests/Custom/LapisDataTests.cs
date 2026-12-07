using LANCommander.Server.Custom.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

/// <summary>The Lapis-owned schema: migrations match the model on every engine and apply beside upstream's tables.</summary>
public class LapisDataTests
{
    public static TheoryData<string> Engines => ["Sqlite", "MySql", "PostgreSql"];

    [Theory]
    [MemberData(nameof(Engines))]
    public void MigrationsMatchTheModel(string engine)
    {
        using DbContext context = engine switch
        {
            "Sqlite" => new LapisSqliteDesignTimeFactory().CreateDbContext([]),
            "MySql" => new LapisMySqlDesignTimeFactory().CreateDbContext([]),
            _ => new LapisPostgreSqlDesignTimeFactory().CreateDbContext([]),
        };

        context.Database.HasPendingModelChanges().ShouldBeFalse($"Run dotnet ef migrations add for the {engine} Lapis context");
        context.Database.GetMigrations().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task SqliteMigrationCreatesOnlyLapisTablesAndCascadesFromGames()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lapis-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";

        try
        {
            // Stand-ins for the upstream tables the Lapis schema refers to
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Games (Id TEXT NOT NULL PRIMARY KEY); CREATE TABLE Users (Id TEXT NOT NULL PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            await using var context = LapisDatabase.Create(LANCommander.Server.Settings.Enums.DatabaseProvider.SQLite, connectionString);

            await context.Database.MigrateAsync();

            (await context.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();

            var gameId = Guid.NewGuid();
            var userId = Guid.NewGuid();

            await context.Database.ExecuteSqlRawAsync("INSERT INTO Games (Id) VALUES ({0}); INSERT INTO Users (Id) VALUES ({1});", gameId, userId);

            var achievement = new LANCommander.Server.Custom.Data.Models.GameAchievement
            {
                Id = Guid.NewGuid(), GameId = gameId, ApiName = "ACH_WIN", DisplayName = "Winner",
                CreatedOn = DateTime.UtcNow, UpdatedOn = DateTime.UtcNow,
            };

            context.GameAchievements.Add(achievement);
            context.UserAchievements.Add(new() { Id = Guid.NewGuid(), UserId = userId, GameAchievementId = achievement.Id, UnlockedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();

            var unlock = await context.UserAchievements.AsNoTracking().SingleAsync();
            unlock.UnlockedAt.Kind.ShouldBe(DateTimeKind.Utc);

            await context.Database.ExecuteSqlRawAsync("DELETE FROM Games WHERE Id = {0}", gameId);

            (await context.GameAchievements.CountAsync()).ShouldBe(0);
            (await context.UserAchievements.CountAsync()).ShouldBe(0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
