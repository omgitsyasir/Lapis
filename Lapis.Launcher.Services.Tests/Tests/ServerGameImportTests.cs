using Lapis.Launcher.Services.Tests.Helpers;
using Lapis.SDK.Enums;
using Lapis.SDK.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using Manifest = Lapis.SDK.Models.Manifest;

namespace Lapis.Launcher.Services.Tests.Tests;

/// <summary>
/// The library sync writes server games into records.db and the launcher's services read them back in upstream's
/// shapes: every multiplayer mode stays with its game, versions drive re-imports, and an install's save never
/// puts stale catalog values back over an import.
/// </summary>
public class ServerGameImportTests : IAsyncLifetime
{
    private readonly TestRecords _records = new();

    public Task InitializeAsync() => _records.Records.MigrateAsync();

    public async Task DisposeAsync() => await _records.DisposeAsync();

    private GameService CreateGameService()
        => new(_records.Store, NullLogger<GameService>.Instance, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    private static Manifest.MultiplayerMode Lan(string description, int maxPlayers) => new()
    {
        Type = MultiplayerType.LAN,
        NetworkProtocol = NetworkProtocol.TCPIP,
        Description = description,
        MinPlayers = 2,
        MaxPlayers = maxPlayers,
    };

    [Fact]
    public async Task Every_mode_of_the_same_type_stays_with_its_game()
    {
        var first = await _records.ImportAsync("Age of Empires II", configure: m => m.MultiplayerModes = [Lan("Versus", 8), Lan("Co-op", 4)]);
        var second = await _records.ImportAsync("Quake III Arena", configure: m => m.MultiplayerModes = [Lan("Deathmatch", 16)]);

        first.MultiplayerModes.Select(m => m.Description).ShouldBe(["Co-op", "Versus"], ignoreOrder: true);
        first.MultiplayerModes.ShouldAllBe(m => m.GameId == first.Id);
        second.MultiplayerModes.Single().MaxPlayers.ShouldBe(16);
    }

    [Fact]
    public async Task Edited_and_removed_modes_are_replaced_and_dropped()
    {
        var id = Guid.NewGuid();
        await _records.ImportAsync("Warcraft III", id, m => m.MultiplayerModes = [Lan("Versus", 8), Lan("Co-op", 4)]);

        var game = await _records.ImportAsync("Warcraft III", id, m => m.MultiplayerModes = [Lan("Versus", 12)]);

        game.MultiplayerModes.Single().MaxPlayers.ShouldBe(12);
    }

    [Fact]
    public async Task Taxonomy_versions_and_identity_come_through()
    {
        var game = await _records.ImportAsync("Half-Life 2", configure: m =>
        {
            m.Version = "1.0.6.8";
            m.VersionId = Guid.NewGuid();
            m.Singleplayer = true;
            m.Genres = [new Manifest.Genre { Name = "Shooter" }, new Manifest.Genre { Name = "shooter" }];
            m.Developers = [new Manifest.Company { Name = "Valve" }];
            m.Engine = new Manifest.Engine { Name = "Source" };
            m.ExternalIds = [new Manifest.GameExternalId { Provider = "Steam", ExternalId = "220" }];
        });

        game.FromServer.ShouldBeTrue();
        game.InLibrary.ShouldBeTrue();
        game.CanonicalId.ShouldBe("steam:220");
        game.LatestVersion.ShouldBe("1.0.6.8");
        game.Singleplayer.ShouldBeTrue();
        game.Genres.Select(g => g.Name).ShouldBe(["Shooter"]);
        game.Developers.Single().Name.ShouldBe("Valve");
        game.Engine!.Name.ShouldBe("Source");
        game.ExternalIds.Single().ExternalId.ShouldBe("220");

        // The same name gets the same id in every game, as the filters expect
        var other = await _records.ImportAsync("Portal", configure: m => m.Genres = [new Manifest.Genre { Name = "Shooter" }]);
        other.Genres.Single().Id.ShouldBe(game.Genres.Single().Id);
    }

    [Fact]
    public async Task Installed_game_without_a_latest_version_id_is_reimported_though_unchanged()
    {
        var versionId = Guid.NewGuid();
        var game = await _records.ImportAsync("Recoil", configure: m => m.Version = "1.0.6.8");
        game.Installed = true;
        game.InstallDirectory = _records.InstallFolder("recoil");
        game.InstalledVersion = "1.0.6.8-reRECOIL";
        game.InstalledVersionId = versionId;
        await _records.Store.SaveInstallAsync(game);

        var importedOn = await _records.Store.GetImportedOnAsync([game.Id]);
        var missing = await _records.Store.GetMissingLatestVersionIdAsync([game.Id]);

        missing.ShouldContain(game.Id);
        ImportService.NeedsImport(new EntityReference { Id = game.Id, UpdatedOn = importedOn[game.Id].AddDays(-1) }, importedOn, missing).ShouldBeTrue();
    }

    [Fact]
    public async Task Game_without_an_installed_version_id_is_not_reimported_on_every_sync()
    {
        var game = await _records.ImportAsync("Old Server Game", configure: m => m.Version = "1.0");
        game.Installed = true;
        game.InstallDirectory = _records.InstallFolder("old");
        game.InstalledVersion = "1.0";
        await _records.Store.SaveInstallAsync(game);

        var importedOn = await _records.Store.GetImportedOnAsync([game.Id]);
        var missing = await _records.Store.GetMissingLatestVersionIdAsync([game.Id]);

        missing.ShouldBeEmpty();
        ImportService.NeedsImport(new EntityReference { Id = game.Id, UpdatedOn = importedOn[game.Id].AddDays(-1) }, importedOn, missing).ShouldBeFalse();
    }

    [Fact]
    public void New_and_changed_games_are_imported()
    {
        var importedOn = DateTime.UtcNow;
        var known = Guid.NewGuid();
        var map = new Dictionary<Guid, DateTime> { [known] = importedOn };
        var none = new HashSet<Guid>();

        ImportService.NeedsImport(new EntityReference { Id = Guid.NewGuid(), UpdatedOn = importedOn }, map, none).ShouldBeTrue();
        ImportService.NeedsImport(new EntityReference { Id = known, UpdatedOn = importedOn.AddMinutes(1) }, map, none).ShouldBeTrue();
        ImportService.NeedsImport(new EntityReference { Id = known, UpdatedOn = importedOn }, map, none).ShouldBeFalse();
    }

    [Fact]
    public async Task Saving_an_install_keeps_what_an_import_stored_since()
    {
        var versionId = Guid.NewGuid();
        var id = Guid.NewGuid();
        var games = CreateGameService();

        var stale = await _records.ImportAsync("Recoil", id, m => m.Version = "1.0.6.8");

        // The import (another scope) stores the offered version while an update holds the old copy
        await _records.ImportAsync("Recoil", id, m => { m.Version = "1.0.6.8-reRECOIL"; m.VersionId = versionId; });

        stale.Installed = true;
        stale.InstallDirectory = _records.InstallFolder("recoil");
        stale.InstalledVersion = "1.0.6.8-reRECOIL";
        stale.InstalledVersionId = versionId;
        await games.UpdateAsync(stale);

        var stored = (await games.GetAsync(id))!;
        stored.LatestVersionId.ShouldBe(versionId);
        stored.LatestVersion.ShouldBe("1.0.6.8-reRECOIL");
        stored.InstallDirectory.ShouldBe(stale.InstallDirectory);
        stored.IsUpdateAvailable().ShouldBeFalse();
        (await games.ReloadAsync(stale))!.LatestVersionId.ShouldBe(versionId);
    }

    [Fact]
    public async Task Library_membership_is_reconciled_and_installed_games_stay_listed()
    {
        var kept = await _records.ImportAsync("Kept");
        var dropped = await _records.ImportAsync("Dropped");
        var installed = await _records.ImportAsync("Installed but dropped");
        installed.Installed = true;
        installed.InstallDirectory = _records.InstallFolder("installed");
        await _records.Store.SaveInstallAsync(installed);

        (await _records.Store.ReconcileLibraryAsync([kept.Id])).ShouldBe((0, 2));

        var library = (await _records.Store.ListLibraryAsync()).Select(g => g.Title).ToList();
        library.ShouldBe(["Installed but dropped", "Kept"], ignoreOrder: true);
        (await _records.Store.GetLibraryIdsAsync()).ShouldBe([kept.Id]);

        // An empty answer is the server failing as often as an empty library: ignored
        (await _records.Store.ReconcileLibraryAsync([])).ShouldBe((0, 0));
        (await _records.Store.GetAsync(dropped.Id))!.InLibrary.ShouldBeFalse();
    }

    [Fact]
    public async Task Another_server_active_sees_these_games_as_not_its_own()
    {
        var game = await _records.ImportAsync("Half-Life 2", configure: m => m.ExternalIds = [new Manifest.GameExternalId { Provider = "Steam", ExternalId = "220" }]);

        _records.ServerKey.Current = "http://other";

        // Its record is still there, under its record id, not the server's game id
        (await _records.Store.GetAsync(game.Id)).ShouldBeNull();
        var byRecord = (await _records.Store.GetAsync(game.RecordId))!;
        byRecord.FromServer.ShouldBeFalse();
        byRecord.Id.ShouldBe(game.RecordId);
        LauncherGameStoreIsLibrary(byRecord).ShouldBeFalse();
    }

    private static bool LauncherGameStoreIsLibrary(Legacy.Game game) => Catalog.LauncherGameStore.IsLibraryGame(game);
}
