using Lapis.Launcher.Records.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Lapis.Launcher.Records.Tests;

public class RecordsPersistenceTests : IAsyncLifetime
{
    private readonly RecordsFixture _fixture = new();

    public Task InitializeAsync() => _fixture.Store.MigrateAsync();

    public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

    private static GameRecord Sample(string canonicalId = "steam:70") => new()
    {
        CanonicalId = canonicalId,
        Title = "Half-Life",
        CreatedOn = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        UpdatedOn = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        MultiplayerProfile = new MultiplayerProfile { Singleplayer = true, Modes = [new MultiplayerModeProfile("LAN", "TCPIP", 2, 32, 0, "Deathmatch")] },
        ProgressionState = new ProgressionState { PlaytimeSeconds = 3600, SessionCount = 2, LastPlayedOn = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) },
        LegacyImportProfile = new LegacyImportProfile { LegacyGameId = Guid.NewGuid(), ServerKey = "http://server", Installed = true },
        SourceBindings = { new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "http://server", ExternalKey = "a", FirstSeenOn = DateTime.UtcNow, LastSeenOn = DateTime.UtcNow } },
        Layers =
        {
            new GameLayer { Kind = GameLayerKind.Base, Name = "base", RootPath = @"C:\Games\Half-Life", TreeHash = "tree:blake3:" + new string('a', 64), CreatedOn = DateTime.UtcNow, UpdatedOn = DateTime.UtcNow },
            new GameLayer { Kind = GameLayerKind.Overlay, Name = "hd-pack", Order = 2, CreatedOn = DateTime.UtcNow, UpdatedOn = DateTime.UtcNow },
            new GameLayer { Kind = GameLayerKind.Overlay, Name = "goldberg", Order = 1, CreatedOn = DateTime.UtcNow, UpdatedOn = DateTime.UtcNow },
        },
        SavePaths = { new GameSavePath { Path = "{InstallDir}/valve/save", Source = PathSources.Manifest } },
        ConfigPaths = { new GameConfigPath { Path = @"HKCU\Software\Valve\Half-Life", Type = GamePathType.Registry, Source = PathSources.Server } },
    };

    [Fact]
    public async Task A_record_and_its_parts_round_trip()
    {
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Add(Sample());
            await context.SaveChangesAsync();
        }

        var record = (await _fixture.Store.FindByCanonicalIdAsync("steam:70")).ShouldNotBeNull();

        record.Identity.ShouldBe(GameIdentity.ForSteam("70"));
        record.CreatedOn.Kind.ShouldBe(DateTimeKind.Utc);
        record.CreatedOn.ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        record.MultiplayerProfile.ShouldBe(Sample().MultiplayerProfile);
        record.ProgressionState!.PlaytimeSeconds.ShouldBe(3600);
        record.ProgressionState.LastPlayedOn!.Value.Kind.ShouldBe(DateTimeKind.Utc);
        record.BaseLayer!.RootPath.ShouldBe(@"C:\Games\Half-Life");
        record.OverlayLayers.Select(l => l.Name).ShouldBe(["goldberg", "hd-pack"]);
        record.SavePaths.Single().Source.ShouldBe(PathSources.Manifest);
        record.ConfigPaths.Single().Type.ShouldBe(GamePathType.Registry);
        (await _fixture.Store.FindByBindingAsync(SourceProviders.LapisServer, "http://server", "a")).ShouldNotBeNull().Id.ShouldBe(record.Id);
    }

    [Fact]
    public async Task Enums_are_stored_by_name()
    {
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Add(Sample());
            await context.SaveChangesAsync();
        }

        await using var connection = new SqliteConnection(LapisRecordsContext.ConnectionString(_fixture.RecordsPath));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(Kind) FROM (SELECT Kind FROM GameLayers ORDER BY Kind)";

        ((string)(await command.ExecuteScalarAsync())!).ShouldBe("Base,Overlay,Overlay");
    }

    [Fact]
    public async Task Canonical_ids_are_unique()
    {
        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        context.GameRecords.Add(new GameRecord { CanonicalId = "steam:70", Title = "a" });
        context.GameRecords.Add(new GameRecord { CanonicalId = "steam:70", Title = "b" });

        await Should.ThrowAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task A_record_has_at_most_one_base_layer()
    {
        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        var record = new GameRecord { CanonicalId = "local:x", Title = "x" };
        record.Layers.Add(new GameLayer { Kind = GameLayerKind.Base, Name = "base" });
        record.Layers.Add(new GameLayer { Kind = GameLayerKind.Base, Name = "base-2" });
        context.GameRecords.Add(record);

        await Should.ThrowAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task A_source_binds_to_one_record()
    {
        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        var first = new GameRecord { CanonicalId = "local:a", Title = "a" };
        var second = new GameRecord { CanonicalId = "local:b", Title = "b" };
        first.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "s", ExternalKey = "k" });
        second.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "s", ExternalKey = "k" });
        context.GameRecords.AddRange(first, second);

        await Should.ThrowAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_a_record_deletes_its_parts()
    {
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Add(Sample());
            await context.SaveChangesAsync();
        }

        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Remove(await context.GameRecords.SingleAsync());
            await context.SaveChangesAsync();

            (await context.GameLayers.CountAsync()).ShouldBe(0);
            (await context.SourceBindings.CountAsync()).ShouldBe(0);
            (await context.GameSavePaths.CountAsync()).ShouldBe(0);
            (await context.GameConfigPaths.CountAsync()).ShouldBe(0);
        }
    }

    [Fact]
    public async Task Migrating_again_does_nothing()
    {
        await _fixture.Store.MigrateAsync();
        await new GameRecordStore(_fixture.Contexts).MigrateAsync();

        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        (await context.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_backup_includes_what_is_still_in_the_wal()
    {
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Add(Sample());
            await context.SaveChangesAsync();
        }

        // Held open so nothing is checkpointed into the main file before the backup
        await using var holder = new SqliteConnection(LapisRecordsContext.ConnectionString(_fixture.RecordsPath));
        await holder.OpenAsync();

        var backup = _fixture.Store.Backup(_fixture.RecordsPath, "Test");

        File.Exists(backup).ShouldBeTrue();
        Path.GetFileName(backup).ShouldStartWith("records-pre-Test-");

        await using var copy = new SqliteConnection($"Data Source={backup};Pooling=False");
        await copy.OpenAsync();
        await using var command = copy.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM GameRecords";

        ((long)(await command.ExecuteScalarAsync())!).ShouldBe(1);
    }

    [Fact]
    public async Task Tree_hashes_are_set_only_on_the_base_still_at_that_folder()
    {
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Add(Sample());
            await context.SaveChangesAsync();
        }

        var record = (await _fixture.Store.FindByCanonicalIdAsync("steam:70"))!;
        var hash = "tree:blake3:" + new string('b', 64);

        (await _fixture.Store.SetBaseTreeHashAsync(record.Id, @"D:\Elsewhere", hash)).ShouldBeFalse();
        (await _fixture.Store.SetBaseTreeHashAsync(record.Id, @"C:\Games\Half-Life", hash)).ShouldBeTrue();
        (await _fixture.Store.GetAsync(record.Id))!.BaseLayer!.TreeHash.ShouldBe(hash);
    }
}
