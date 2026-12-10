using Lapis.Launcher.Data;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using LegacyGame = Lapis.Launcher.Data.Models.Game;
using LegacyExternalId = Lapis.Launcher.Data.Models.GameExternalId;
using LegacyMode = Lapis.Launcher.Data.Models.MultiplayerMode;
using LegacySession = Lapis.Launcher.Data.Models.PlaySession;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;
using ManifestSavePath = Lapis.SDK.Models.Manifest.SavePath;

namespace Lapis.Launcher.Records.Tests;

public class LegacyAdoptionTests : IAsyncLifetime
{
    private const string Server = "http://server.lan:1337";

    private readonly RecordsFixture _fixture = new();
    private DatabaseContext _legacy = null!;

    public async Task InitializeAsync()
    {
        await _fixture.Store.MigrateAsync();
        _legacy = await _fixture.CreateLegacyAsync();
    }

    public async Task DisposeAsync()
    {
        await _legacy.DisposeAsync();
        await _fixture.DisposeAsync();
    }

    private async Task<LegacyGame> AddGameAsync(string title, string? steam = null, string? gog = null, GameType type = GameType.MainGame,
        GameInstallLocation installTo = GameInstallLocation.OwnDirectory, bool showInLibrary = true, string? installDirectory = null)
    {
        var game = new LegacyGame
        {
            Id = Guid.NewGuid(),
            Title = title,
            Type = type,
            InstallTo = installTo,
            ShowInLibrary = showInLibrary,
            Installed = installDirectory != null,
            InstallDirectory = installDirectory,
            InstalledVersion = installDirectory != null ? "1.0" : null,
        };

        if (steam != null)
            game.ExternalIds!.Add(new LegacyExternalId { Id = Guid.NewGuid(), Provider = "Steam", ExternalId = steam });

        if (gog != null)
            game.ExternalIds!.Add(new LegacyExternalId { Id = Guid.NewGuid(), Provider = "GOG", ExternalId = gog });

        _legacy.Games!.Add(game);
        await _legacy.SaveChangesAsync();

        return game;
    }

    private Task<LibrarySyncResult> AdoptAsync(string server = Server) => _fixture.Adopter.AdoptAsync(_legacy, server);

    private async Task<List<GameRecord>> RecordsAsync() => await _fixture.Store.ListAsync();

    private Task<GameRecord?> RecordForAsync(LegacyGame game, string server = Server)
        => _fixture.Store.FindByBindingAsync(SourceProviders.LapisServer, server, game.Id.ToString("D"));

    [Fact]
    public void Server_keys_are_scheme_host_and_port_lowercase()
    {
        LegacyGameAdopter.ServerKey(new Uri("HTTPS://Server.Example:8443/some/path?q=1")).ShouldBe("https://server.example:8443");
        LegacyGameAdopter.ServerKey(null).ShouldBe("");
    }

    [Fact]
    public async Task Games_get_records_with_store_or_local_identities()
    {
        var steam = await AddGameAsync("Half-Life 2", steam: "220");
        var gog = await AddGameAsync("The Witcher", gog: "1207658924");
        var both = await AddGameAsync("Portal", steam: "400", gog: "123");
        var local = await AddGameAsync("My Homebrew Game");
        var standalone = await AddGameAsync("Expansion With Its Own Folder", type: GameType.Expansion);
        await AddGameAsync("A Mod", type: GameType.Mod, installTo: GameInstallLocation.BaseGameDirectory);
        await AddGameAsync("Hidden Expansion", type: GameType.Expansion, showInLibrary: false);

        var result = await AdoptAsync("HTTP://Server.LAN:1337/");

        result.ShouldBe(new LibrarySyncResult(Seen: 5, Created: 5, Linked: 0, Updated: 0, Unchanged: 0, Failed: 0));
        (await RecordForAsync(steam))!.CanonicalId.ShouldBe("steam:220");
        (await RecordForAsync(gog))!.CanonicalId.ShouldBe("gog:1207658924");
        (await RecordForAsync(both))!.CanonicalId.ShouldBe("steam:400");
        (await RecordForAsync(local))!.CanonicalId.ShouldBe("local:my-homebrew-game");
        (await RecordForAsync(standalone))!.CanonicalId.ShouldBe("local:expansion-with-its-own-folder");

        var record = (await RecordForAsync(steam))!;
        record.Title.ShouldBe("Half-Life 2");
        record.SourceBindings.Single().ShouldSatisfyAllConditions(
            b => b.Provider.ShouldBe(SourceProviders.LapisServer),
            b => b.Scope.ShouldBe(Server),
            b => b.ExternalKey.ShouldBe(steam.Id.ToString("D")));
        record.LegacyImportProfile!.LegacyGameId.ShouldBe(steam.Id);
        record.BaseLayer.ShouldBeNull();
    }

    [Fact]
    public async Task Adopting_again_changes_nothing()
    {
        var install = _fixture.InstallFolder("hl2");
        var game = await AddGameAsync("Half-Life 2", steam: "220", installDirectory: install);
        await AddGameAsync("Doom");
        await AddGameAsync("Doom");
        await WriteManifestAsync(game, install, "{InstallDir}/hl2/save");
        AddSessions(game, (new DateTime(2026, 3, 1, 10, 0, 0), new DateTime(2026, 3, 1, 11, 0, 0)));
        await _legacy.SaveChangesAsync();

        await AdoptAsync();
        var before = await RecordsAsync();

        var again = await AdoptAsync();

        again.ShouldBe(new LibrarySyncResult(Seen: 3, Created: 0, Linked: 0, Updated: 0, Unchanged: 3, Failed: 0));

        var after = await RecordsAsync();
        after.Select(r => (r.Id, r.CanonicalId, r.UpdatedOn)).ShouldBe(before.Select(r => (r.Id, r.CanonicalId, r.UpdatedOn)));
        after.SelectMany(r => r.SavePaths).Count().ShouldBe(1);
        after.SelectMany(r => r.Layers).Count().ShouldBe(1);
    }

    [Fact]
    public async Task Titles_that_slug_alike_get_numbered_local_ids()
    {
        // Added in the other order: numbering follows the titles (ordinal), not the order games were imported
        var second = await AddGameAsync("Doom!");
        var first = await AddGameAsync("DOOM");

        await AdoptAsync();

        (await RecordForAsync(first))!.CanonicalId.ShouldBe("local:doom");
        (await RecordForAsync(second))!.CanonicalId.ShouldBe("local:doom-2");
    }

    [Fact]
    public async Task The_base_layer_follows_the_install()
    {
        var install = _fixture.InstallFolder("hl2");
        var game = await AddGameAsync("Half-Life 2", steam: "220", installDirectory: install);
        await WriteManifestAsync(game, install, "{InstallDir}/hl2/save", @"HKEY_CURRENT_USER\Software\Valve\Half-Life 2");

        await AdoptAsync();

        var record = (await RecordForAsync(game))!;
        record.BaseLayer.ShouldNotBeNull().ShouldSatisfyAllConditions(
            l => l.RootPath.ShouldBe(install),
            l => l.Version.ShouldBe("1.0"),
            l => l.Order.ShouldBe(0),
            l => l.Name.ShouldBe("base"));
        record.SavePaths.Select(p => (p.Path, p.Type, p.Source)).OrderBy(p => p.Path).ShouldBe(
        [
            ("{InstallDir}/hl2/save", GamePathType.File, PathSources.Manifest),
            (@"HKEY_CURRENT_USER\Software\Valve\Half-Life 2", GamePathType.Registry, PathSources.Manifest),
        ]);

        // A hash of the files there, then the game moves: the hash no longer applies
        (await _fixture.Store.SetBaseTreeHashAsync(record.Id, install, "tree:blake3:" + new string('a', 64))).ShouldBeTrue();

        var moved = _fixture.InstallFolder("hl2-moved");
        game.InstallDirectory = moved;
        await WriteManifestAsync(game, moved, "{InstallDir}/hl2/save");
        await _legacy.SaveChangesAsync();

        (await AdoptAsync()).Updated.ShouldBe(1);

        record = (await RecordForAsync(game))!;
        record.BaseLayer!.RootPath.ShouldBe(moved);
        record.BaseLayer.TreeHash.ShouldBeNull();
        record.BaseLayer.HashedOn.ShouldBeNull();
        record.SavePaths.Select(p => p.Path).ShouldBe(["{InstallDir}/hl2/save"]);

        // A new version in the same folder also clears the hash
        await _fixture.Store.SetBaseTreeHashAsync(record.Id, moved, "tree:blake3:" + new string('b', 64));
        game.InstalledVersion = "1.1";
        await _legacy.SaveChangesAsync();
        await AdoptAsync();
        (await RecordForAsync(game))!.BaseLayer!.TreeHash.ShouldBeNull();

        // Uninstalled: the base goes, the record and what it knew about saves stay
        game.Installed = false;
        game.InstallDirectory = null;
        await _legacy.SaveChangesAsync();
        await AdoptAsync();

        record = (await RecordForAsync(game))!;
        record.BaseLayer.ShouldBeNull();
        record.SavePaths.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_local_record_moves_to_its_store_id_once_known_and_keeps_the_old_one_as_an_alias()
    {
        var game = await AddGameAsync("Half-Life");
        await AdoptAsync();
        var record = (await RecordForAsync(game))!;
        record.CanonicalId.ShouldBe("local:half-life");

        _legacy.Set<LegacyExternalId>().Add(new LegacyExternalId { Id = Guid.NewGuid(), GameId = game.Id, Provider = "steam", ExternalId = "70" });
        await _legacy.SaveChangesAsync();
        _legacy.ChangeTracker.Clear();

        (await AdoptAsync()).Updated.ShouldBe(1);

        var moved = (await RecordForAsync(game))!;
        moved.Id.ShouldBe(record.Id);
        moved.CanonicalId.ShouldBe("steam:70");
        moved.Aliases.Select(a => a.CanonicalId).ShouldBe(["local:half-life"]);
        (await _fixture.Store.FindByCanonicalIdAsync("local:half-life"))!.Id.ShouldBe(record.Id);

        // The old id is never given to another game
        var another = await AddGameAsync("Half Life");
        await AdoptAsync();
        (await RecordForAsync(another))!.CanonicalId.ShouldBe("local:half-life-2");
    }

    [Fact]
    public async Task One_store_id_from_two_servers_is_one_record_but_two_games_on_one_server_stay_apart()
    {
        var first = await AddGameAsync("Half-Life 2", steam: "220");
        await AdoptAsync();

        // Another server's copy of the same game: the same record, a second binding
        (await AdoptAsync("http://other-server")).ShouldBe(new LibrarySyncResult(Seen: 1, Created: 0, Linked: 1, Updated: 0, Unchanged: 0, Failed: 0));

        var record = (await RecordForAsync(first))!;
        record.SourceBindings.Select(b => b.Scope).OrderBy(s => s).ShouldBe(["http://other-server", Server]);
        (await RecordForAsync(first, "http://other-server"))!.Id.ShouldBe(record.Id);

        // A second game on this server with the same AppID (a dedicated server build, say) isn't merged into it
        var second = await AddGameAsync("Half-Life 2 Dedicated Server", steam: "220");
        await AdoptAsync();

        var separate = (await RecordForAsync(second))!;
        separate.Id.ShouldNotBe(record.Id);
        separate.CanonicalId.ShouldBe("local:half-life-2-dedicated-server");
    }

    [Fact]
    public async Task Play_sessions_and_multiplayer_modes_become_profiles()
    {
        var game = await AddGameAsync("Quake III Arena");
        game.Singleplayer = true;
        // Added through the set: a child with its key already set, added to a tracked game's collection, is taken as an existing row
        _legacy.Set<LegacyMode>().Add(new LegacyMode { Id = Guid.NewGuid(), GameId = game.Id, Type = MultiplayerType.Online, NetworkProtocol = NetworkProtocol.TCPIP, MinPlayers = 2, MaxPlayers = 16 });
        _legacy.Set<LegacyMode>().Add(new LegacyMode { Id = Guid.NewGuid(), GameId = game.Id, Type = MultiplayerType.LAN, NetworkProtocol = NetworkProtocol.TCPIP, MinPlayers = 2, MaxPlayers = 64 });
        AddSessions(game,
            (new DateTime(2026, 3, 1, 10, 0, 0), new DateTime(2026, 3, 1, 11, 30, 0)),
            (new DateTime(2026, 3, 5, 20, 0, 0), new DateTime(2026, 3, 5, 20, 15, 0)),
            (new DateTime(2026, 3, 6, 9, 0, 0), null));
        await _legacy.SaveChangesAsync();

        await AdoptAsync();

        var record = (await RecordForAsync(game))!;
        record.MultiplayerProfile!.Singleplayer.ShouldBeTrue();
        record.MultiplayerProfile.Modes.Select(m => (m.Type, m.MaxPlayers)).ShouldBe([("LAN", 64), ("Online", 16)]);
        record.ProgressionState.ShouldBe(new ProgressionState
        {
            FirstPlayedOn = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc),
            LastPlayedOn = new DateTime(2026, 3, 6, 9, 0, 0, DateTimeKind.Utc),
            PlaytimeSeconds = (90 + 15) * 60,
            SessionCount = 3,
        });
    }

    [Fact]
    public async Task LANCommander_db_is_only_read()
    {
        await AddGameAsync("Half-Life 2", steam: "220");
        var tablesBefore = await LegacyTablesAsync();

        await AdoptAsync();

        (await LegacyTablesAsync()).ShouldBe(tablesBefore);
        tablesBefore.ShouldNotContain("GameRecords");
        (await _legacy.Games!.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Records_outlive_their_games_leaving_LANCommander_db()
    {
        var game = await AddGameAsync("Half-Life 2", steam: "220");
        await AdoptAsync();

        _legacy.Games!.Remove(game);
        await _legacy.SaveChangesAsync();
        await AdoptAsync();

        (await RecordsAsync()).Single().CanonicalId.ShouldBe("steam:220");
    }

    [Fact]
    public async Task Ended_local_play_sessions_count_beside_upstream_ones_and_only_once()
    {
        var game = await AddGameAsync("Quake III Arena");
        AddSessions(game, (new DateTime(2026, 3, 1, 10, 0, 0), new DateTime(2026, 3, 1, 11, 0, 0)));
        await _legacy.SaveChangesAsync();
        await AdoptAsync();

        var recordId = (await RecordForAsync(game))!.Id;
        var start = new DateTime(2026, 3, 2, 20, 0, 0, DateTimeKind.Utc);
        var session = (await _fixture.Store.StartLocalPlaySessionAsync(recordId, "device-1", start))!.Value;
        await _fixture.Store.EndLocalPlaySessionAsync(session, start.AddMinutes(30));
        await _fixture.Store.StartLocalPlaySessionAsync(recordId, "device-1", start.AddDays(1)); // never ended: not counted

        var expected = new ProgressionState
        {
            FirstPlayedOn = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc),
            LastPlayedOn = start.AddMinutes(30),
            PlaytimeSeconds = 90 * 60,
            SessionCount = 2,
        };

        (await RecordForAsync(game))!.ProgressionState.ShouldBe(expected);

        // Adoption recomputes the same sum, so nothing changes
        (await AdoptAsync()).Unchanged.ShouldBe(1);
        (await RecordForAsync(game))!.ProgressionState.ShouldBe(expected);
    }

    private void AddSessions(LegacyGame game, params (DateTime Start, DateTime? End)[] sessions)
    {
        foreach (var (start, end) in sessions)
            _legacy.Set<LegacySession>().Add(new LegacySession { Id = Guid.NewGuid(), GameId = game.Id, UserId = Guid.NewGuid(), Start = start, End = end });
    }

    private static async Task WriteManifestAsync(LegacyGame game, string installDirectory, params string[] savePaths)
    {
        await ManifestHelper.WriteAsync(new ManifestGame
        {
            Id = game.Id,
            Title = game.Title,
            SavePaths = savePaths.Select(p => new ManifestSavePath
            {
                Id = Guid.NewGuid(),
                Path = p,
                Type = p.StartsWith("HKEY_", StringComparison.Ordinal) ? SavePathType.Registry : SavePathType.File,
            }).ToList(),
        }, installDirectory);
    }

    private async Task<List<string>> LegacyTablesAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_fixture.LegacyPath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));

        return tables;
    }
}
