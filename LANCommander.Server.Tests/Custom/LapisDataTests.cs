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
                command.CommandText = StandInTables;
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

    const string StandInTables =
        "CREATE TABLE Games (Id TEXT NOT NULL PRIMARY KEY); CREATE TABLE Users (Id TEXT NOT NULL PRIMARY KEY); " +
        "CREATE TABLE GameSaves (Id TEXT NOT NULL PRIMARY KEY); CREATE TABLE PlaySessions (Id TEXT NOT NULL PRIMARY KEY);";

    [Fact]
    public async Task SaveMetadataFollowsUpstreamSavesSessionsAndDevices()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lapis-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";

        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = StandInTables;
                await command.ExecuteNonQueryAsync();
            }

            await using var context = LapisDatabase.Create(LANCommander.Server.Settings.Enums.DatabaseProvider.SQLite, connectionString);
            await context.Database.MigrateAsync();

            Guid userId = Guid.NewGuid(), parentId = Guid.NewGuid(), childId = Guid.NewGuid(), sessionId = Guid.NewGuid();

            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO Users (Id) VALUES ({0}); INSERT INTO GameSaves (Id) VALUES ({1}); INSERT INTO GameSaves (Id) VALUES ({2}); INSERT INTO PlaySessions (Id) VALUES ({3});",
                userId, parentId, childId, sessionId);

            var device = new LANCommander.Server.Custom.Data.Models.ClientDevice
            {
                Id = Guid.NewGuid(), UserId = userId, DeviceId = Guid.NewGuid(), Name = "Desktop", FirstSeen = DateTime.UtcNow, LastSeen = DateTime.UtcNow,
            };

            context.ClientDevices.Add(device);
            context.SaveMetadata.Add(new() { GameSaveId = parentId, ClientDeviceId = device.Id });
            context.SaveMetadata.Add(new() { GameSaveId = childId, ClientDeviceId = device.Id, ParentSaveId = parentId, IsRollback = true });
            context.PlaySessionDevices.Add(new() { PlaySessionId = sessionId, ClientDeviceId = device.Id });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            // Upstream culls the parent: the child keeps its row, without a parent
            await context.Database.ExecuteSqlRawAsync("DELETE FROM GameSaves WHERE Id = {0}", parentId);

            var child = await context.SaveMetadata.AsNoTracking().SingleAsync();
            child.GameSaveId.ShouldBe(childId);
            child.ParentSaveId.ShouldBeNull();

            // Upstream deletes the session, then the user: everything of theirs goes
            await context.Database.ExecuteSqlRawAsync("DELETE FROM PlaySessions WHERE Id = {0}", sessionId);
            (await context.PlaySessionDevices.CountAsync()).ShouldBe(0);

            await context.Database.ExecuteSqlRawAsync("DELETE FROM Users WHERE Id = {0}", userId);
            (await context.ClientDevices.CountAsync()).ShouldBe(0);
            (await context.SaveMetadata.AsNoTracking().SingleAsync()).ClientDeviceId.ShouldBeNull();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
