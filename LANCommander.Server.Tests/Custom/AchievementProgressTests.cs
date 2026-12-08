using System.Text;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

/// <summary>Incremental achievement progress: monotonic merging, auto-unlock at the maximum, and import of maximums.</summary>
public class AchievementProgressTests
{
    static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(10, 5, 0, 10)]   // never goes back
    [InlineData(5, 10, 0, 10)]
    [InlineData(5, 30, 25, 25)]  // clamped to the maximum
    [InlineData(0, -3, 0, 0)]    // never negative
    public void CurrentProgressOnlyMovesForward(int existing, int incoming, int max, int expected) =>
        AchievementProgressMath.MergeCurrent(existing, incoming, max).ShouldBe(expected);

    [Fact]
    public void SchemaMaximumWinsOverReportedOnes()
    {
        AchievementProgressMath.MergeMax(25, 50, 10).ShouldBe(25);
        AchievementProgressMath.MergeMax(0, 50, 0).ShouldBe(50);
        AchievementProgressMath.MergeMax(0, 0, 10).ShouldBe(10);
        AchievementProgressMath.IsComplete(25, 25).ShouldBeTrue();
        AchievementProgressMath.IsComplete(5, 0).ShouldBeFalse();
    }

    [Fact]
    public async Task OutOfOrderReportsFromSeveralPcsNeverRegress()
    {
        await using var db = await TestDatabase.CreateAsync(maxProgress: 50);

        await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId, [Update(30, Now.AddMinutes(-1))], Now);
        // A second PC's older, lower report arrives later
        var response = await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId, [Update(12, Now.AddMinutes(-10))], Now);

        var state = response.Progress.ShouldHaveSingleItem();
        state.CurrentProgress.ShouldBe(30);
        state.MaxProgress.ShouldBe(50);
        state.Unlocked.ShouldBeFalse();
        response.Unlocked.ShouldBeEmpty();

        var stored = await db.Context.UserAchievementProgress.AsNoTracking().SingleAsync();
        stored.CurrentProgress.ShouldBe(30);
        stored.UpdatedAt.ShouldBe(Now.AddMinutes(-1));
    }

    [Fact]
    public async Task ReachingTheMaximumUnlocksOnceAtTheReportTime()
    {
        await using var db = await TestDatabase.CreateAsync(maxProgress: 25);
        var reachedAt = Now.AddMinutes(-5);

        // Over the maximum, in the same batch as an earlier report
        var response = await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId,
            [Update(18, Now.AddMinutes(-20)), Update(40, reachedAt), Update(3, Now.AddMinutes(-30)), new AchievementProgressUpdate { ApiName = "NOPE", CurrentProgress = 1 }], Now);

        response.Unlocked.ShouldBe(["ACH_KILLS"]);
        response.Unknown.ShouldBe(["NOPE"]);
        response.Progress.ShouldHaveSingleItem().CurrentProgress.ShouldBe(25);

        var unlock = await db.Context.UserAchievements.AsNoTracking().SingleAsync();
        unlock.UnlockedAt.ShouldBe(reachedAt);

        // A later report of completion keeps the earlier unlock; an earlier one moves it back
        db.Context.ChangeTracker.Clear();
        (await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId, [Update(25, Now)], Now)).Unlocked.ShouldBeEmpty();
        (await db.Context.UserAchievements.AsNoTracking().SingleAsync()).UnlockedAt.ShouldBe(reachedAt);

        db.Context.ChangeTracker.Clear();
        await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId, [Update(25, reachedAt.AddHours(-1))], Now);
        (await db.Context.UserAchievements.AsNoTracking().SingleAsync()).UnlockedAt.ShouldBe(reachedAt.AddHours(-1));
    }

    [Fact]
    public async Task ReportedMaximumIsUsedWhenTheSchemaHasNone()
    {
        await using var db = await TestDatabase.CreateAsync(maxProgress: 0);

        var first = await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId, [new AchievementProgressUpdate { ApiName = "ACH_KILLS", CurrentProgress = 4 }], Now);
        first.Progress.Single().MaxProgress.ShouldBe(0);
        first.Unlocked.ShouldBeEmpty();

        var second = await AchievementService.ApplyProgressAsync(db.Context, db.GameId, db.UserId,
            [new AchievementProgressUpdate { ApiName = "ACH_KILLS", CurrentProgress = 10, MaxProgress = 10, UpdatedAt = Now.AddDays(1) }], Now);

        second.Unlocked.ShouldBe(["ACH_KILLS"]);
        // Future times are clamped to now
        (await db.Context.UserAchievements.AsNoTracking().SingleAsync()).UnlockedAt.ShouldBe(Now);
    }

    [Fact]
    public void GoldbergImportReadsProgressMaximums()
    {
        const string achievements = """
            [
              { "name": "ACH_DIRECT", "displayName": "Direct", "maxProgress": 50 },
              { "name": "ACH_GBE", "displayName": "gbe_fork", "progress": { "min_val": "0", "max_val": "25", "value": { "operation": "statvalue", "operand1": "stat_kills" } } },
              { "name": "ACH_STAT", "displayName": "From stats.json", "progress": { "value": { "operation": "statvalue", "operand1": "stat_wins" } } },
              { "name": "ACH_PLAIN", "displayName": "Plain" }
            ]
            """;
        const string stats = """
            [ { "name": "stat_wins", "type": "int", "default": "0", "max": "100" }, { "name": "stat_time", "type": "float", "default": "0" } ]
            """;

        var result = new AchievementImportResult();
        var maximums = GoldbergAchievementImporter.ParseStatMaximums(Encoding.UTF8.GetBytes(stats), result);
        var parsed = GoldbergAchievementImporter.Parse(Encoding.UTF8.GetBytes(achievements), result, maximums);

        parsed.Select(a => a.MaxProgress).ShouldBe([50, 25, 100, 0]);
        result.Warnings.ShouldBeEmpty();
    }

    static AchievementProgressUpdate Update(int current, DateTime at) =>
        new() { ApiName = "ACH_KILLS", CurrentProgress = current, MaxProgress = 0, UpdatedAt = at };

    /// <summary>A migrated SQLite Lapis database beside stand-ins for upstream's tables, with one game, user and achievement.</summary>
    sealed class TestDatabase : IAsyncDisposable
    {
        string _path = "";

        public LapisDbContext Context { get; private set; } = null!;
        public Guid GameId { get; } = Guid.NewGuid();
        public Guid UserId { get; } = Guid.NewGuid();

        public static async Task<TestDatabase> CreateAsync(int maxProgress)
        {
            var db = new TestDatabase { _path = Path.Combine(Path.GetTempPath(), $"lapis-progress-{Guid.NewGuid():N}.db") };
            var connectionString = $"Data Source={db._path};Pooling=False";

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Games (Id TEXT NOT NULL PRIMARY KEY); CREATE TABLE Users (Id TEXT NOT NULL PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            db.Context = LapisDatabase.Create(LANCommander.Server.Settings.Enums.DatabaseProvider.SQLite, connectionString);
            await db.Context.Database.MigrateAsync();
            await db.Context.Database.ExecuteSqlRawAsync("INSERT INTO Games (Id) VALUES ({0}); INSERT INTO Users (Id) VALUES ({1});", db.GameId, db.UserId);

            db.Context.GameAchievements.Add(new GameAchievement
            {
                Id = Guid.NewGuid(), GameId = db.GameId, ApiName = "ACH_KILLS", DisplayName = "Kills",
                MaxProgress = maxProgress, CreatedOn = Now, UpdatedOn = Now,
            });
            await db.Context.SaveChangesAsync();
            db.Context.ChangeTracker.Clear();

            return db;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(_path);
        }
    }
}
