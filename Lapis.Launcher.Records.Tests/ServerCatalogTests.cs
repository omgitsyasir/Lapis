using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Connectivity;
using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Records.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Lapis.Launcher.Records.Tests;

/// <summary>The live library sync's writer, the catalog read over records.db, transfer jobs and the lapis.db import.</summary>
public class ServerCatalogTests : IAsyncLifetime
{
    private const string Server = "http://server.lan:1337";

    private readonly RecordsFixture _fixture = new();

    public Task InitializeAsync() => _fixture.Store.MigrateAsync();

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    private static ServerGameDocument Game(Guid id, string title, string? steam = null, string server = Server) => new()
    {
        ServerKey = server,
        ServerGameId = id,
        Title = title,
        ExternalIds = steam == null ? [] : [new ExternalIdEntry("Steam", steam)],
        InLibrary = true,
        ImportedOn = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    /// <summary>One sync of a server game, as the library import does it.</summary>
    private async Task<RecordOutcome> SyncAsync(ServerGameDocument game, InstallDocument? install = null)
    {
        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;

        var resolved = await ServerCatalogWriter.ResolveAsync(context, game, now);
        await ServerCatalogWriter.ApplyGameAsync(context, resolved, game, now);

        if (install != null)
            await ServerCatalogWriter.ApplyInstallAsync(context, resolved.Record, install, ownFolder: true, now);

        return await RecordReconciler.SaveAsync(context, resolved, now);
    }

    private Task<GameRecord?> RecordForAsync(Guid id, string server = Server)
        => _fixture.Store.FindByBindingAsync(SourceProviders.LapisServer, server, id.ToString("D"));

    [Fact]
    public void Server_keys_are_scheme_host_and_port_lowercase()
    {
        ServerCatalogWriter.ServerKey(new Uri("HTTPS://Server.Example:8443/some/path?q=1")).ShouldBe("https://server.example:8443");
        ServerCatalogWriter.ServerKey(null).ShouldBe("");
        ServerCatalogWriter.NormalizeServerKey(" HTTP://Server.LAN:1337/ ").ShouldBe(Server);
    }

    [Fact]
    public async Task Syncing_again_changes_nothing()
    {
        var id = Guid.NewGuid();
        (await SyncAsync(Game(id, "Half-Life 2", "220"))).ShouldBe(RecordOutcome.Created);
        var before = (await RecordForAsync(id))!;

        (await SyncAsync(Game(id, "Half-Life 2", "220"))).ShouldBe(RecordOutcome.Unchanged);
        (await RecordForAsync(id))!.UpdatedOn.ShouldBe(before.UpdatedOn);
    }

    [Fact]
    public async Task The_base_layer_follows_the_install()
    {
        var id = Guid.NewGuid();
        var install = _fixture.InstallFolder("hl2");

        await SyncAsync(Game(id, "Half-Life 2", "220"), new InstallDocument(true, install, "1.0", null, null));

        var record = (await RecordForAsync(id))!;
        record.BaseLayer!.RootPath.ShouldBe(install);
        (await _fixture.Store.SetBaseTreeHashAsync(record.Id, install, "tree:blake3:" + new string('a', 64))).ShouldBeTrue();

        // Moved: the hash no longer applies
        var moved = _fixture.InstallFolder("hl2-moved");
        (await SyncAsync(Game(id, "Half-Life 2", "220"), new InstallDocument(true, moved, "1.0", null, null))).ShouldBe(RecordOutcome.Updated);
        record = (await RecordForAsync(id))!;
        record.BaseLayer!.RootPath.ShouldBe(moved);
        record.BaseLayer.TreeHash.ShouldBeNull();
        record.Installation!.InstallDirectory.ShouldBe(moved);

        // A new version in the same folder clears it too
        await _fixture.Store.SetBaseTreeHashAsync(record.Id, moved, "tree:blake3:" + new string('b', 64));
        await SyncAsync(Game(id, "Half-Life 2", "220"), new InstallDocument(true, moved, "1.1", null, null));
        (await RecordForAsync(id))!.BaseLayer!.TreeHash.ShouldBeNull();

        // Uninstalled: the base and the folder go, the record stays
        await SyncAsync(Game(id, "Half-Life 2", "220"), new InstallDocument(false, null, null, null, null));
        record = (await RecordForAsync(id))!;
        record.BaseLayer.ShouldBeNull();
        record.Installation!.State.ShouldBe("Available");
        record.Installation.InstallDirectory.ShouldBeNull();
    }

    [Fact]
    public async Task A_local_record_moves_to_its_store_id_once_known_and_keeps_the_old_one_as_an_alias()
    {
        var id = Guid.NewGuid();
        await SyncAsync(Game(id, "Half-Life"));
        var record = (await RecordForAsync(id))!;
        record.CanonicalId.ShouldBe("local:half-life");

        (await SyncAsync(Game(id, "Half-Life", "70"))).ShouldBe(RecordOutcome.Updated);

        var moved = (await RecordForAsync(id))!;
        moved.Id.ShouldBe(record.Id);
        moved.CanonicalId.ShouldBe("steam:70");
        moved.Aliases.Select(a => a.CanonicalId).ShouldBe(["local:half-life"]);

        // The old id is never given to another game
        var another = Guid.NewGuid();
        await SyncAsync(Game(another, "Half Life"));
        (await RecordForAsync(another))!.CanonicalId.ShouldBe("local:half-life-2");
    }

    [Fact]
    public async Task One_store_id_from_two_servers_is_one_record_but_two_games_on_one_server_stay_apart()
    {
        var first = Guid.NewGuid();
        await SyncAsync(Game(first, "Half-Life 2", "220"));
        (await SyncAsync(Game(Guid.NewGuid(), "Half-Life 2", "220", "http://other-server"))).ShouldBe(RecordOutcome.Linked);

        var record = (await RecordForAsync(first))!;
        record.SourceBindings.Select(b => b.Scope).OrderBy(s => s).ShouldBe(["http://other-server", Server]);

        var second = Guid.NewGuid();
        await SyncAsync(Game(second, "Half-Life 2 Dedicated Server", "220"));

        var separate = (await RecordForAsync(second))!;
        separate.Id.ShouldNotBe(record.Id);
        separate.CanonicalId.ShouldBe("local:half-life-2-dedicated-server");
    }

    [Fact]
    public async Task The_catalog_reads_records_as_game_entities_with_capabilities()
    {
        var id = Guid.NewGuid();
        var install = _fixture.InstallFolder("hl2");
        await SyncAsync(Game(id, "Half-Life 2", "220"), new InstallDocument(true, install, "1.0", null, null));

        var context = new FixedCapabilityContext(new CapabilityContext(ConnectivityState.Local));
        var catalog = new RecordCatalogService(_fixture.Contexts, context);

        var game = (await catalog.ResolveAsync(CatalogKey.ForSteam(220)))!;
        game.Title.ShouldBe("Half-Life 2");
        game.State.ShouldBe(GameState.Installed);
        game.Install!.Directory.ShouldBe(install);
        game.Sources.Single().Kind.ShouldBe(GameSourceKind.Server);
        (await catalog.FindBySourceAsync(SourceProviders.LapisServer, Server, id.ToString("D")))!.Id.ShouldBe(game.Id);
        (await catalog.ListAsync()).Select(g => g.Id).ShouldBe([game.Id]);

        // No server: server-only actions are off, local ones on
        var local = catalog.CapabilitiesOf(game);
        local.CanPlay.ShouldBeTrue();
        local.CanReportIssue.ShouldBeFalse();
        local.HasServerTools.ShouldBeFalse();

        // Its server, online: on
        context.Set(new CapabilityContext(ConnectivityState.From(Server, reachable: true, signedIn: true)));
        var online = catalog.CapabilitiesOf(game);
        online.CanReportIssue.ShouldBeTrue();
        online.ShowsServerCloudStatus.ShouldBeTrue();

        // Another server is active: this game's server isn't, so off again
        context.Set(new CapabilityContext(ConnectivityState.From("http://other", reachable: true, signedIn: true)));
        catalog.CapabilitiesOf(game).CanReportIssue.ShouldBeFalse();
        catalog.CapabilitiesOf(game).ShowsServerCloudStatus.ShouldBeFalse();
    }

    [Fact]
    public async Task Cached_metadata_fills_gaps_and_artwork_is_recorded_once()
    {
        var id = Guid.NewGuid();
        await SyncAsync(Game(id, "Half-Life 2", "220"));
        var recordId = (await RecordForAsync(id))!.Id;
        var catalog = new RecordCatalogService(_fixture.Contexts);

        var changes = 0;
        catalog.Changed += (_, _) => changes++;

        Directory.CreateDirectory(_fixture.MediaFolder);
        var fileId = Guid.NewGuid();
        var poster = Path.Combine(_fixture.MediaFolder, $"{fileId}-lapisart");
        await File.WriteAllTextAsync(poster, "jpeg");

        var steam = new GameMetadata
        {
            Description = "Rise and shine.",
            Developers = ["Valve"],
            Genres = ["Shooter"],
            ReleasedOn = new DateTime(2004, 11, 16, 0, 0, 0, DateTimeKind.Utc),
            Protection = new ProtectionInfo(["Steam"], [], "Requires Steam", false),
            Source = "steam",
        };

        (await catalog.SaveAsync(recordId, steam, [new ArtworkImage(ArtworkKind.Poster, poster), new ArtworkImage(ArtworkKind.Screenshot, null, "https://cdn/1.jpg")])).ShouldBeTrue();

        var stored = (await catalog.GetMetadataAsync(recordId))!;
        stored.Description.ShouldBe("Rise and shine.");
        stored.Developers.ShouldBe(["Valve"]);
        stored.Protection.Drm.ShouldBe(["Steam"]);

        // A second store page fills only what's missing
        await catalog.SaveAsync(recordId, new GameMetadata { Description = "Other", Publishers = ["Valve"] }, [new ArtworkImage(ArtworkKind.Poster, poster)]);
        stored = (await catalog.GetMetadataAsync(recordId))!;
        stored.Description.ShouldBe("Rise and shine.");
        stored.Publishers.ShouldBe(["Valve"]);

        var record = (await _fixture.Store.GetAsync(recordId))!;
        var row = record.Artwork.Single(a => a.Kind == "Poster");
        row.LocalPath.ShouldBe(poster);
        row.FileId.ShouldBe(fileId);
        row.Crc32.ShouldBe("lapisart");
        row.MediaType.ShouldBe("Cover");
        record.Artwork.Count(a => a.Kind == "Screenshot").ShouldBe(1);

        var artwork = await catalog.GetArtworkAsync(recordId);
        artwork.Images.Single(i => i.Kind == ArtworkKind.Poster).LocalPath.ShouldBe(poster);
        changes.ShouldBe(2);

        // Nothing for a record that isn't there
        (await catalog.SaveAsync(Guid.NewGuid(), steam, [])).ShouldBeFalse();
    }

    [Fact]
    public async Task Transfer_jobs_survive_a_restart_as_interrupted()
    {
        var jobs = new TransferJobStore(_fixture.Contexts);
        var now = DateTime.UtcNow;

        var running = new TransferJob
        {
            Id = Guid.NewGuid(),
            Kind = TransferKind.ToolRun,
            Status = TransferStatus.Running,
            CatalogKey = CatalogKey.ForSteam(620),
            Title = "Portal 2",
            DriverKey = "external-tool",
            Progress = 40,
            LogTail = ["line 1", "line 2"],
            DriverState = "{\"x\":1}",
            CreatedOn = now,
            UpdatedOn = now,
        };

        var done = running with { Id = Guid.NewGuid(), Status = TransferStatus.Completed, Title = "Portal", CreatedOn = now.AddMinutes(-5) };

        await jobs.SaveAsync(running);
        await jobs.SaveAsync(done);

        (await jobs.MarkInterruptedAsync()).ShouldBe(1);

        var restored = (await jobs.GetAsync(running.Id))!;
        restored.Status.ShouldBe(TransferStatus.Interrupted);
        restored.CatalogKey.ShouldBe(CatalogKey.ForSteam(620));
        restored.LogTail.ShouldBe(["line 1", "line 2"]);
        restored.DriverState.ShouldBe("{\"x\":1}");
        (await jobs.ListAsync()).Select(j => j.Title).ShouldBe(["Portal 2", "Portal"]);

        // Replacing a kind's list keeps those given and drops the rest
        await jobs.ReplaceAsync(TransferKind.ToolRun, [done with { Progress = 100 }]);
        (await jobs.ListAsync(TransferKind.ToolRun)).Single().ShouldSatisfyAllConditions(
            j => j.Id.ShouldBe(done.Id),
            j => j.Progress.ShouldBe(100));

        (await jobs.DeleteAsync(done.Id)).ShouldBeTrue();
        (await jobs.ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Lapis_db_is_copied_into_records_db_once_on_migration()
    {
        // A fresh records.db beside an older launcher's lapis.db
        await using var fixture = new RecordsFixture();

        using (var lapis = new SqliteConnection($"Data Source={fixture.LapisDbPath};Pooling=False"))
        {
            lapis.Open();
            using var command = lapis.CreateCommand();
            command.CommandText = """
                CREATE TABLE Lapis_KeyValues (Key TEXT PRIMARY KEY, Value TEXT NOT NULL, UpdatedOn TEXT NOT NULL);
                CREATE TABLE Lapis_PendingUnlocks (UserId TEXT NOT NULL, GameId TEXT NOT NULL, ApiName TEXT NOT NULL, UnlockedAt TEXT NOT NULL, PRIMARY KEY (UserId, GameId, ApiName));
                INSERT INTO Lapis_KeyValues VALUES ('identity:persona', 'Gordon', '2026-01-01T00:00:00Z');
                INSERT INTO Lapis_KeyValues VALUES ('sources:runs', '[]', '2026-01-01T00:00:00Z');
                INSERT INTO Lapis_PendingUnlocks VALUES ('u', 'g', 'ACH_WIN', '2026-01-01T00:00:00Z');
                """;
            command.ExecuteNonQuery();
        }

        await fixture.Store.MigrateAsync();

        await using (var context = await fixture.Contexts.CreateDbContextAsync())
        {
            (await context.KeyValues.SingleAsync(k => k.Key == "identity:persona")).Value.ShouldBe("Gordon");
            (await context.PendingUnlocks.CountAsync()).ShouldBe(1);
            (await context.KeyValues.AnyAsync(k => k.Key == LapisDbImporter.MarkerKey)).ShouldBeTrue();

            // Edited since: a second migration run (a new start) doesn't copy the old value back
            (await context.KeyValues.SingleAsync(k => k.Key == "identity:persona")).Value = "Alyx";
            await context.SaveChangesAsync();
        }

        SqliteConnection.ClearAllPools();
        await new GameRecordStore(fixture.Contexts).MigrateAsync();

        await using (var context = await fixture.Contexts.CreateDbContextAsync())
            (await context.KeyValues.SingleAsync(k => k.Key == "identity:persona")).Value.ShouldBe("Alyx");

        File.Exists(fixture.LapisDbPath).ShouldBeTrue();
    }
}
