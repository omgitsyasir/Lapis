using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;
using ManifestSavePath = Lapis.SDK.Models.Manifest.SavePath;

namespace Lapis.Launcher.Records.Tests;

/// <summary>The one-time import of the retired LANCommander.db into records.db.</summary>
public class LegacyImportTests : IAsyncLifetime
{
    private const string Server = "http://server.lan:1337";

    private readonly RecordsFixture _fixture = new();
    private LegacyDb _legacy = null!;

    public async Task InitializeAsync()
    {
        await _fixture.Store.MigrateAsync();
        _legacy = new LegacyDb(_fixture.LegacyPath);
    }

    public async Task DisposeAsync()
    {
        _legacy.Dispose();
        await _fixture.DisposeAsync();
    }

    private Task<LibrarySyncResult> ImportAsync(string server = Server)
        => _fixture.Importer.ImportOnceAsync(_fixture.LegacyPath, server, _fixture.MediaFolder);

    private Task<GameRecord?> RecordForAsync(Guid gameId, string server = Server)
        => _fixture.Store.FindByBindingAsync(SourceProviders.LapisServer, server, gameId.ToString("D"));

    [Fact]
    public async Task Games_get_records_with_store_or_local_identities()
    {
        var steam = _legacy.AddGame("Half-Life 2", steam: "220");
        var gog = _legacy.AddGame("The Witcher", gog: "1207658924");
        var both = _legacy.AddGame("Portal", steam: "400", gog: "123");
        var local = _legacy.AddGame("My Homebrew Game");
        var standalone = _legacy.AddGame("Expansion With Its Own Folder", type: (int)GameType.Expansion);
        var mod = _legacy.AddGame("A Mod", steam: "999", type: (int)GameType.Mod, installTo: (int)GameInstallLocation.BaseGameDirectory);

        var result = await ImportAsync("HTTP://Server.LAN:1337/");

        result.ShouldBe(new LibrarySyncResult(Seen: 6, Created: 6, Linked: 0, Updated: 0, Unchanged: 0, Failed: 0));
        (await RecordForAsync(steam))!.CanonicalId.ShouldBe("steam:220");
        (await RecordForAsync(gog))!.CanonicalId.ShouldBe("gog:1207658924");
        (await RecordForAsync(both))!.CanonicalId.ShouldBe("steam:400");
        (await RecordForAsync(local))!.CanonicalId.ShouldBe("local:my-homebrew-game");
        (await RecordForAsync(standalone))!.CanonicalId.ShouldBe("local:expansion-with-its-own-folder");

        // A game that isn't shown in the library is kept (its install state matters) but hidden, and never takes a store id
        var hidden = (await RecordForAsync(mod))!;
        hidden.Hidden.ShouldBeTrue();
        hidden.CanonicalId.ShouldBe("local:a-mod");

        var record = (await RecordForAsync(steam))!;
        record.Title.ShouldBe("Half-Life 2");
        record.Hidden.ShouldBeFalse();
        record.SourceBindings.Single().ShouldSatisfyAllConditions(
            b => b.Provider.ShouldBe(SourceProviders.LapisServer),
            b => b.Scope.ShouldBe(Server),
            b => b.ExternalKey.ShouldBe(steam.ToString("D")));
        record.ServerEntries.Single().ShouldSatisfyAllConditions(
            e => e.ServerKey.ShouldBe(Server),
            e => e.ServerGameId.ShouldBe(steam),
            e => e.ServerCreatedOn.ShouldBe(new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        record.BaseLayer.ShouldBeNull();
    }

    [Fact]
    public async Task It_runs_once_and_never_writes_the_old_file()
    {
        _legacy.AddGame("Half-Life 2", steam: "220");
        var tables = _legacy.Tables();
        var length = new FileInfo(_fixture.LegacyPath).Length;

        (await _fixture.Importer.IsImportedAsync()).ShouldBeFalse();
        (await ImportAsync()).Created.ShouldBe(1);
        (await _fixture.Importer.IsImportedAsync()).ShouldBeTrue();

        // A second start (or a game added to the old file since) changes nothing
        _legacy.AddGame("Doom");
        (await ImportAsync()).ShouldBe(LibrarySyncResult.Empty);
        (await _fixture.Store.ListAsync()).Count.ShouldBe(1);

        _legacy.Tables().ShouldBe(tables);
        tables.ShouldNotContain("GameRecords");
        File.Exists(_fixture.LegacyPath).ShouldBeTrue();
        new FileInfo(_fixture.LegacyPath).Length.ShouldBeGreaterThanOrEqualTo(length);
    }

    [Fact]
    public async Task A_missing_file_is_nothing_to_do_and_isnt_marked()
    {
        _legacy.Dispose();
        File.Delete(_fixture.LegacyPath);

        (await ImportAsync()).ShouldBe(LibrarySyncResult.Empty);
        (await _fixture.Importer.IsImportedAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Titles_that_slug_alike_get_numbered_local_ids()
    {
        // Added in the other order: numbering follows the titles (ordinal), not the order games were added
        var second = _legacy.AddGame("Doom!");
        var first = _legacy.AddGame("DOOM");

        await ImportAsync();

        (await RecordForAsync(first))!.CanonicalId.ShouldBe("local:doom");
        (await RecordForAsync(second))!.CanonicalId.ShouldBe("local:doom-2");
    }

    [Fact]
    public async Task Installs_become_installations_base_layers_and_manifest_save_paths()
    {
        var install = _fixture.InstallFolder("hl2");
        var game = _legacy.AddGame("Half-Life 2", steam: "220", installDirectory: install, version: "1.0", options: "{\"fov\":90}");
        await WriteManifestAsync(game, install, "{InstallDir}/hl2/save", @"HKEY_CURRENT_USER\Software\Valve\Half-Life 2");

        await ImportAsync();

        var record = (await RecordForAsync(game))!;
        record.BaseLayer.ShouldNotBeNull().ShouldSatisfyAllConditions(
            l => l.RootPath.ShouldBe(install),
            l => l.Version.ShouldBe("1.0"),
            l => l.Name.ShouldBe("base"));
        record.Installation.ShouldNotBeNull().ShouldSatisfyAllConditions(
            i => i.State.ShouldBe("Installed"),
            i => i.InstallDirectory.ShouldBe(install),
            i => i.InstalledVersion.ShouldBe("1.0"),
            i => i.Options.ShouldBe("{\"fov\":90}"));
        record.SavePaths.Select(p => (p.Path, p.Type, p.Source)).OrderBy(p => p.Path).ShouldBe(
        [
            ("{InstallDir}/hl2/save", GamePathType.File, PathSources.Manifest),
            (@"HKEY_CURRENT_USER\Software\Valve\Half-Life 2", GamePathType.Registry, PathSources.Manifest),
        ]);
    }

    [Fact]
    public async Task Play_sessions_and_multiplayer_modes_become_profiles()
    {
        var game = _legacy.AddGame("Quake III Arena");
        _legacy.Insert("MultiplayerModes", ("Id", Guid.NewGuid()), ("GameId", game), ("Type", (int)MultiplayerType.Online), ("NetworkProtocol", (int)NetworkProtocol.TCPIP), ("MinPlayers", 2), ("MaxPlayers", 16), ("Spectators", 0));
        _legacy.Insert("MultiplayerModes", ("Id", Guid.NewGuid()), ("GameId", game), ("Type", (int)MultiplayerType.LAN), ("NetworkProtocol", (int)NetworkProtocol.TCPIP), ("MinPlayers", 2), ("MaxPlayers", 64), ("Spectators", 0));
        _legacy.AddSession(game, new DateTime(2026, 3, 1, 10, 0, 0), new DateTime(2026, 3, 1, 11, 30, 0));
        _legacy.AddSession(game, new DateTime(2026, 3, 5, 20, 0, 0), new DateTime(2026, 3, 5, 20, 15, 0));
        _legacy.AddSession(game, new DateTime(2026, 3, 6, 9, 0, 0), null);

        await ImportAsync();

        var record = (await RecordForAsync(game))!;
        record.MultiplayerProfile!.Modes.Select(m => (m.Type, m.MaxPlayers)).ShouldBe([("LAN", 64), ("Online", 16)]);
        record.ProgressionState.ShouldBe(new ProgressionState
        {
            FirstPlayedOn = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc),
            LastPlayedOn = new DateTime(2026, 3, 6, 9, 0, 0, DateTimeKind.Utc),
            PlaytimeSeconds = (90 + 15) * 60,
            SessionCount = 3,
        });

        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        (await context.LocalPlaySessions.CountAsync(s => s.GameRecordId == record.Id && s.ServerSessionId != null)).ShouldBe(3);
    }

    [Fact]
    public async Task Ended_local_play_sessions_count_beside_imported_ones()
    {
        var game = _legacy.AddGame("Quake III Arena");
        _legacy.AddSession(game, new DateTime(2026, 3, 1, 10, 0, 0), new DateTime(2026, 3, 1, 11, 0, 0));
        await ImportAsync();

        var recordId = (await RecordForAsync(game))!.Id;
        var start = new DateTime(2026, 3, 2, 20, 0, 0, DateTimeKind.Utc);
        var session = (await _fixture.Store.StartLocalPlaySessionAsync(recordId, "device-1", start))!.Value;
        await _fixture.Store.EndLocalPlaySessionAsync(session, start.AddMinutes(30));

        var progression = (await RecordForAsync(game))!.ProgressionState!;
        progression.PlaytimeSeconds.ShouldBe(90 * 60);
        progression.SessionCount.ShouldBe(2);
        progression.LastPlayedOn.ShouldBe(start.AddMinutes(30));
    }

    [Fact]
    public async Task Metadata_taxonomy_library_and_cached_media_come_over()
    {
        var game = _legacy.AddGame("Half-Life 2", steam: "220");
        _legacy.Insert("Games", ("Id", Guid.NewGuid()), ("Title", "Not in a library"));
        var valve = _legacy.AddNamed("Companies", "Valve");
        var shooter = _legacy.AddNamed("Genres", "Shooter");
        var source = _legacy.AddNamed("Engines", "Source");
        _legacy.Insert("GameDeveloper", ("GameId", game), ("DeveloperId", valve));
        _legacy.Insert("GamePublisher", ("GameId", game), ("PublisherId", valve));
        _legacy.Insert("GameGenre", ("GamesId", game), ("GenresId", shooter));

        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_fixture.LegacyPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Games SET EngineId = $engine, Description = 'Rise and shine.' WHERE Id = $id";
            command.Parameters.AddWithValue("$engine", source.ToString("D").ToUpperInvariant());
            command.Parameters.AddWithValue("$id", game.ToString("D").ToUpperInvariant());
            command.ExecuteNonQuery();
        }

        var library = Guid.NewGuid();
        _legacy.Insert("Libraries", ("Id", library), ("UserId", Guid.NewGuid()));
        _legacy.Insert("LibraryGame", ("LibraryId", library), ("GameId", game));

        var cover = Guid.NewGuid();
        var missing = Guid.NewGuid();
        _legacy.Insert("Media", ("Id", Guid.NewGuid()), ("GameId", game), ("FileId", cover), ("Type", (int)MediaType.Cover), ("Crc32", "ABCD1234"), ("MimeType", "image/jpeg"));
        _legacy.Insert("Media", ("Id", Guid.NewGuid()), ("GameId", game), ("FileId", missing), ("Type", (int)MediaType.Logo), ("Crc32", "00000000"));
        Directory.CreateDirectory(_fixture.MediaFolder);
        var coverPath = Path.Combine(_fixture.MediaFolder, $"{cover}-ABCD1234");
        await File.WriteAllTextAsync(coverPath, "jpeg");

        await ImportAsync();

        var record = (await RecordForAsync(game))!;
        record.Metadata.ShouldNotBeNull().ShouldSatisfyAllConditions(
            m => m.Description.ShouldBe("Rise and shine."),
            m => m.Engine.ShouldBe("Source"),
            m => m.Taxonomy.Developers.ShouldBe(["Valve"]),
            m => m.Taxonomy.Publishers.ShouldBe(["Valve"]),
            m => m.Taxonomy.Genres.ShouldBe(["Shooter"]));
        record.ServerEntries.Single().InLibrary.ShouldBeTrue();

        var poster = record.Artwork.Single(a => a.Kind == "Poster");
        poster.LocalPath.ShouldBe(coverPath);
        poster.FileId.ShouldBe(cover);
        record.Artwork.Single(a => a.Kind == "Logo").LocalPath.ShouldBeNull();

        var other = (await _fixture.Store.ListAsync()).Single(r => r.Title == "Not in a library");
        other.ServerEntries.Single().InLibrary.ShouldBeFalse();
    }

    [Fact]
    public async Task Tools_and_server_users_come_over()
    {
        var game = _legacy.AddGame("Half-Life 2", steam: "220");
        var tool = Guid.NewGuid();
        var user = Guid.NewGuid();
        _legacy.Insert("Tools", ("Id", tool), ("Name", "Hammer"), ("LatestVersion", "2.0"));
        _legacy.Insert("GameTool", ("GameId", game), ("ToolId", tool), ("Installed", true), ("InstallDirectory", @"C:\Tools\Hammer"), ("InstalledVersion", "2.0"));
        _legacy.Insert("Users", ("Id", user), ("UserName", "gordon"), ("Alias", "Gordon"));

        await ImportAsync();

        await using var context = await _fixture.Contexts.CreateDbContextAsync();
        var serverTool = await context.ServerTools.SingleAsync();
        serverTool.ShouldSatisfyAllConditions(
            t => t.ServerKey.ShouldBe(Server),
            t => t.Name.ShouldBe("Hammer"),
            t => t.GameIds.ShouldBe([game]));
        (await context.GameToolInstalls.SingleAsync()).ShouldSatisfyAllConditions(
            t => t.Installed.ShouldBeTrue(),
            t => t.InstallDirectory.ShouldBe(@"C:\Tools\Hammer"));

        var stored = await context.KeyValues.SingleAsync(k => k.Key == ServerUsers.Key(Server, user));
        ServerUsers.Parse(stored.Value).ShouldBe(new ServerUser(user, "gordon", "Gordon"));
    }

    [Fact]
    public async Task One_store_id_already_held_by_another_servers_record_links_to_it()
    {
        // records.db already has the game from another server (a live sync since)
        var other = Guid.NewGuid();
        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            var document = new ServerGameDocument { ServerKey = "http://other-server", ServerGameId = other, Title = "Half-Life 2", ExternalIds = [new ExternalIdEntry("Steam", "220")] };
            var resolved = await ServerCatalogWriter.ResolveAsync(context, document, DateTime.UtcNow);
            await ServerCatalogWriter.ApplyGameAsync(context, resolved, document, DateTime.UtcNow);
            await RecordReconciler.SaveAsync(context, resolved, DateTime.UtcNow);
        }

        var game = _legacy.AddGame("Half-Life 2", steam: "220");

        (await ImportAsync()).Linked.ShouldBe(1);

        var record = (await RecordForAsync(game))!;
        record.Id.ShouldBe((await RecordForAsync(other, "http://other-server"))!.Id);
        record.SourceBindings.Select(b => b.Scope).OrderBy(s => s).ShouldBe(["http://other-server", Server]);
    }

    private static async Task WriteManifestAsync(Guid gameId, string installDirectory, params string[] savePaths)
    {
        await ManifestHelper.WriteAsync(new ManifestGame
        {
            Id = gameId,
            Title = "Game",
            SavePaths = savePaths.Select(p => new ManifestSavePath
            {
                Id = Guid.NewGuid(),
                Path = p,
                Type = p.StartsWith("HKEY_", StringComparison.Ordinal) ? SavePathType.Registry : SavePathType.File,
            }).ToList(),
        }, installDirectory);
    }
}
