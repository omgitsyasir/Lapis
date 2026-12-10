using LANCommander.Custom.Contracts;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Updates;
using Microsoft.Data.Sqlite;
using Semver;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

/// <summary>Lapis's own version, the update mapping onto the base version, and the pre-migration backup.</summary>
public class LapisVersionTests
{
    [Fact]
    public void VersionsComeFromTheBuild()
    {
        SemVersion.TryParse(LapisVersionInfo.Version, SemVersionStyles.Strict, out _).ShouldBeTrue();
        LapisVersionInfo.Version.ShouldNotBe("0.0.0");

        // The base is the version every LANCommander assembly carries
        var serverVersion = typeof(LapisGitHubService).Assembly.GetName().Version!;
        LapisVersionInfo.LANCommanderVersion.ShouldBe(serverVersion.ToString(3));

        LapisVersionInfo.Display.ShouldBe($"Lapis v{LapisVersionInfo.Version} (based on LANCommander v{LapisVersionInfo.LANCommanderVersion})");
    }

    [Fact]
    public void BuildsAreStampedAsReleaseOrMilestoneAndCommit()
    {
        var version = SemVersion.Parse(LapisVersionInfo.Version, SemVersionStyles.Strict);

        if (LapisVersionInfo.IsDevBuild)
        {
            // Anything but a lapis-v* tag build: {LapisVersion}-dev.{milestone}+{commit}
            version.Prerelease.ShouldBe(LapisVersionInfo.Milestone == "" ? "dev" : $"dev.{LapisVersionInfo.Milestone}");
            version.Metadata.ShouldNotBeNullOrEmpty();
        }
        else
        {
            version.IsRelease.ShouldBeTrue();
            version.Metadata.ShouldBeEmpty();
        }
    }

    [Fact]
    public void TheApiVersionIsStampedApartFromTheAssemblyVersion()
    {
        SemVersion.TryParse(LapisVersionInfo.ApiVersion, SemVersionStyles.Strict, out var api).ShouldBeTrue();
        api!.IsRelease.ShouldBeTrue();
    }

    [Theory]
    [InlineData("2.2.1", "2.2.2")]
    [InlineData("2.3.0-rc.1", "2.3.0")]
    public void ANewerLapisReleaseComparesAboveTheRunningBase(string current, string expected)
    {
        var running = SemVersion.Parse(current, SemVersionStyles.Strict);
        var above = LapisGitHubService.AboveBase(running);

        above.ToString().ShouldBe(expected);
        running.ComparePrecedenceTo(above).ShouldBeLessThan(0);
    }

    [Fact]
    public async Task BackupCopiesTheDatabaseBeforeMigrating()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lapis-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var source = $"Data Source={Path.Combine(root, "LANCommander.db")};Pooling=False";

        try
        {
            await using (var connection = new SqliteConnection(source))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE Games (Id TEXT); INSERT INTO Games VALUES ('a');";
                await command.ExecuteNonQueryAsync();
            }

            var timestamp = new DateTime(2026, 12, 7, 15, 30, 0);
            var backups = Path.Combine(root, "Backups");

            var first = await LapisDatabaseBackup.BackupAsync(source, backups, timestamp);
            var second = await LapisDatabaseBackup.BackupAsync(source, backups, timestamp);

            Path.GetFileName(first).ShouldBe($"pre-lapis-{LapisVersionInfo.Version}-20261207-153000.db");
            second.ShouldNotBe(first);

            await using (var copy = new SqliteConnection($"Data Source={first};Pooling=False;Mode=ReadOnly"))
            {
                await copy.OpenAsync();
                await using var command = copy.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM Games";
                Convert.ToInt32(await command.ExecuteScalarAsync()).ShouldBe(1);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=does-not-exist-yet.db")]
    public async Task NothingToBackUp(string connectionString)
    {
        (await LapisDatabaseBackup.BackupAsync(connectionString, Path.GetTempPath())).ShouldBeNull();
    }
}
