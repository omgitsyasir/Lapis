using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using LANCommander.Custom.Contracts.Devices;
using LANCommander.Launcher.Custom.Devices;
using LANCommander.Launcher.Custom.Library;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

public class LapisLibraryAndDeviceTests
{
    [Fact]
    public void ManifestReadsLapisPackerOutputAndSplitsSavesFromConfig()
    {
        // As LapisPacker's saves.Manifest marshals it, with a field this launcher doesn't know
        var json = """
            {
              "schema": 1,
              "generatedBy": "LapisPacker 0.4.0",
              "generatedOn": "2026-11-30T18:04:05Z",
              "appId": 1245620,
              "title": "Elden Ring",
              "engine": "Proprietary",
              "platforms": ["windows"],
              "graphics": ["DirectX 12"],
              "steamFeatures": ["achievements", "cloud", "stats"],
              "executables": [{ "path": "Game/eldenring.exe", "platform": "windows", "arch": "x64" }],
              "saves": [
                { "path": "%APPDATA%/EldenRing", "windows": true, "linux": false, "sources": ["pcgw", "probe"], "files": ["ER0000.sl2"], "kind": "save" },
                { "path": "%APPDATA%/EldenRing/GraphicsConfig.xml", "windows": true, "linux": false, "sources": ["pcgw"], "kind": "config", "note": "graphics" },
                { "path": "HKEY_CURRENT_USER/Software/FromSoftware", "registry": true, "windows": true, "linux": false, "sources": ["probe"], "kind": "Config" }
              ],
              "ignored": [],
              "futureField": { "nested": true }
            }
            """;

        var manifest = LapisPackerManifest.Parse(json);

        Assert.NotNull(manifest);
        Assert.Equal(1u * 1245620, manifest!.AppId);
        Assert.Equal("Proprietary", manifest.Engine);
        Assert.Equal(["DirectX 12"], manifest.Graphics);
        Assert.Equal(3, manifest.SteamFeatures.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 18, 4, 5, TimeSpan.Zero), manifest.GeneratedOn);
        Assert.Equal("Game/eldenring.exe", Assert.Single(manifest.Executables).Path);

        var save = Assert.Single(manifest.SavePaths);
        Assert.Equal("%APPDATA%/EldenRing", save.Path);
        Assert.Equal(["pcgw", "probe"], save.Sources);
        Assert.Equal(["ER0000.sl2"], save.Files);

        var config = manifest.ConfigPaths.ToList();
        Assert.Equal(2, config.Count);
        Assert.True(config[1].Registry);
        Assert.Equal("graphics", config[0].Note);
    }

    [Fact]
    public void ManifestToleratesOtherCasingWrongTypesAndMissingSections()
    {
        var manifest = LapisPackerManifest.Parse("""
            { "AppID": "570", "Title": "Dota 2", "Graphics": "not a list", "saves": [ { "path": "" }, { "PATH": "~/.dota" } ], }
            """);

        Assert.NotNull(manifest);
        Assert.Equal(570u, manifest!.AppId);
        Assert.Empty(manifest.Graphics);
        Assert.Empty(manifest.Executables);
        Assert.Equal("~/.dota", Assert.Single(manifest.SavePaths).Path);
        Assert.Null(manifest.Engine);

        Assert.Null(LapisPackerManifest.Parse("not json"));
        Assert.Null(LapisPackerManifest.Parse("[1, 2]"));
        Assert.Null(LapisPackerManifest.TryRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
    }

    [Fact]
    public void StateFindsTheGameIdForTheServerWhateverTheUrlsSpelling()
    {
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var state = LapisPackerState.Parse($$"""
            {
              "servers": {
                "http://lan.local:1337": { "gameId": "{{mine}}", "savePaths": { "a": "b" }, "lastVersion": "1.0" },
                "https://elsewhere.example": { "gameId": "{{other}}" },
                "http://broken": { "gameId": "not-a-guid" }
              }
            }
            """);

        Assert.NotNull(state);
        Assert.Equal(2, state!.GameIds.Count);
        Assert.Equal(mine, state.GameIdFor(new Uri("http://LAN.local:1337/")));
        Assert.Equal(other, state.GameIdFor(new Uri("https://elsewhere.example")));
        Assert.Null(state.GameIdFor(new Uri("http://lan.local:8080")));
        Assert.Equal("http://lan.local:1337", LapisPackerState.NormalizeServer(" HTTP://LAN.local:1337/ "));
    }

    [Fact]
    public void MatcherPrefersIdsThenSteamAppIdThenAnUnambiguousTitle()
    {
        var doom = new ServerGameRef(Guid.NewGuid(), "DOOM (1993)", "Doom");
        var portal = new ServerGameRef(Guid.NewGuid(), "Portal 2", "Portal2", "620");
        var quake = new ServerGameRef(Guid.NewGuid(), "Quake", "Quake");
        var games = new[] { doom, portal, quake };

        InstallFolderInfo Folder(string name, Guid[]? packer = null, Guid[]? earlier = null, uint? appId = null, string? title = null)
            => new($@"C:\Games\{name}", name, packer ?? [], earlier ?? [], appId, title);

        // LapisPacker's id beats a title that names another game
        var byPacker = InstallScanMatcher.Match(Folder("Quake", packer: [Guid.NewGuid(), doom.Id]), games);
        Assert.Equal((doom.Id, InstallScanMatchKind.LapisPackerId), (byPacker!.Game.Id, byPacker.Kind));

        Assert.Equal(InstallScanMatchKind.InstallManifest, InstallScanMatcher.Match(Folder("whatever", earlier: [quake.Id]), games)!.Kind);

        var bySteam = InstallScanMatcher.Match(Folder("P2", appId: 620), games);
        Assert.Equal((portal.Id, InstallScanMatchKind.SteamAppId), (bySteam!.Game.Id, bySteam.Kind));
        Assert.True(bySteam.IsStrong);

        var byTitle = InstallScanMatcher.Match(Folder("doom-1993"), games);
        Assert.Equal(doom.Id, byTitle!.Game.Id);
        Assert.False(byTitle.IsStrong);

        Assert.Equal(portal.Id, InstallScanMatcher.Match(Folder("Portal2"), games)!.Game.Id);
        Assert.Null(InstallScanMatcher.Match(Folder("Half-Life"), games));

        // Two games reading the same is no match
        var twins = new[] { new ServerGameRef(Guid.NewGuid(), "Tetris"), new ServerGameRef(Guid.NewGuid(), "TETRIS") };
        Assert.Null(InstallScanMatcher.Match(Folder("Tetris"), twins));
    }

    [Fact]
    public void DistinctKeepsTheStrongestFolderPerGame()
    {
        var game = new ServerGameRef(Guid.NewGuid(), "Quake");
        var guess = (new InstallFolderInfo(@"C:\A\Quake", "Quake", [], [], null, null), new InstallScanMatch(game, InstallScanMatchKind.Title));
        var sure = (new InstallFolderInfo(@"D:\B\q1", "q1", [game.Id], [], null, null), new InstallScanMatch(game, InstallScanMatchKind.LapisPackerId));

        var kept = Assert.Single(InstallScanMatcher.Distinct([guess, sure]));

        Assert.Equal(@"D:\B\q1", kept.Folder.Path);
    }

    [Fact]
    public void ReadFolderPicksUpLapisPackerFilesAndEarlierInstalls()
    {
        var folder = Directory.CreateTempSubdirectory("lapis-scan-").FullName;

        try
        {
            var packed = Guid.NewGuid();
            var earlier = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(folder, ".lapispacker"));
            File.WriteAllText(Path.Combine(folder, ".lapispacker", "lapis.json"), $$"""{ "servers": { "http://x": { "gameId": "{{packed}}" } } }""");
            File.WriteAllText(Path.Combine(folder, "lapis_manifest.json"), "\uFEFF{ \"appId\": 10, \"title\": \"Counter-Strike\" }");
            Directory.CreateDirectory(Path.Combine(folder, ".lancommander", earlier.ToString()));
            Directory.CreateDirectory(Path.Combine(folder, ".lancommander", "Scripts"));

            var info = InstallScanService.ReadFolder(folder);

            Assert.Equal([packed], info.LapisPackerGameIds);
            Assert.Equal([earlier], info.InstallManifestGameIds);
            Assert.Equal(10u, info.AppId);
            Assert.Equal("Counter-Strike", info.ManifestTitle);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void DeviceHeadersGoOnlyToTheServerAndKeepWhatsSet()
    {
        var server = new Uri("http://lan.local:1337");

        Assert.True(LapisDeviceHeadersHandler.IsToServer(new Uri("http://LAN.local:1337/api/Saves/Upload"), server));
        Assert.False(LapisDeviceHeadersHandler.IsToServer(new Uri("https://api.github.com/repos"), server));
        Assert.False(LapisDeviceHeadersHandler.IsToServer(new Uri("http://lan.local:8080/"), server));
        Assert.False(LapisDeviceHeadersHandler.IsToServer(new Uri("http://lan.local:1337/"), null));

        var id = Guid.NewGuid();
        var request = new HttpRequestMessage(HttpMethod.Get, "http://lan.local:1337/api/Games");
        request.Headers.TryAddWithoutValidation(LapisDeviceHeaders.Os, "Already set");

        LapisDeviceHeadersHandler.Apply(request, id, "Living Room PC ✓");

        Assert.Equal(id.ToString(), request.Headers.GetValues(LapisDeviceHeaders.Id).Single());
        Assert.Equal("Living Room PC ✓", Uri.UnescapeDataString(request.Headers.GetValues(LapisDeviceHeaders.Name).Single()));
        Assert.Equal("Already set", request.Headers.GetValues(LapisDeviceHeaders.Os).Single());
    }

    [Fact]
    public void DeviceNamesAreCleanedLikeTheServerDoes()
    {
        Assert.Null(LapisDevice.Clean("  \t "));
        Assert.Equal("Desk PC", LapisDevice.Clean(" Desk\u0007 PC "));
        Assert.Equal(LapisDeviceHeaders.MaxNameLength, LapisDevice.Clean(new string('x', 300))!.Length);
    }
}
