using System.IO.Compression;
using System.Text;
using LANCommander.Custom.Contracts.ConfigPaths;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using LANCommander.Server.Custom.ConfigPaths;
using LANCommander.Server.Custom.Devices;
using LANCommander.Server.Custom.Saves;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

/// <summary>Save archive indexing, the latest-download matcher, device names and config path validation.</summary>
public class LapisSaveAndDeviceTests
{
    static MemoryStream SaveZip(Action<ZipArchive> fill)
    {
        var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            fill(archive);

        stream.Position = 0;
        return stream;
    }

    static void Add(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    [Fact]
    public void IndexListsEachSavePathsFilesFromTheManifest()
    {
        var files = Guid.NewGuid();
        var registry = Guid.NewGuid();

        var manifest = new LANCommander.SDK.Models.Manifest.Game
        {
            Id = Guid.NewGuid(),
            Title = "Test",
            SavePaths =
            [
                new() { Id = files, Type = SavePathType.File, Path = @"%APPDATA%\Test\Saves", WorkingDirectory = "{InstallDir}", Platforms = RuntimePlatform.Windows },
                new() { Id = registry, Type = SavePathType.Registry, Path = @"HKEY_CURRENT_USER\Software\Test" },
            ],
        };

        using var zip = SaveZip(archive =>
        {
            Add(archive, ManifestHelper.ManifestFilename, ManifestHelper.Serialize(manifest));
            Add(archive, $"Files/{files}/slot1.sav", "one");
            Add(archive, $"Files/{files}/sub/slot2.sav", "two!");
            Add(archive, "_registry0.reg", "Windows Registry Editor Version 5.00");
        });

        var index = SaveArchiveIndex.Read(zip);

        index.FileCount.ShouldBe(2);
        index.RegistryFiles.ShouldBe(["_registry0.reg"]);
        index.Paths.Count.ShouldBe(2);

        var path = index.Paths.Single(p => p.Id == files);
        path.Path.ShouldBe(@"%APPDATA%\Test\Saves");
        path.Type.ShouldBe("File");
        path.FileCount.ShouldBe(2);
        path.Files.Select(f => f.Path).ShouldBe(["slot1.sav", "sub/slot2.sav"]);
        path.Files[1].Size.ShouldBe(4);

        index.Paths.Single(p => p.Id == registry).Type.ShouldBe("Registry");

        var listed = SaveArchiveIndex.FromJson(index.ToJson())!.WithoutFiles();
        listed.Paths.Single(p => p.Id == files).Files.ShouldBeEmpty();
        listed.Paths.Single(p => p.Id == files).FileCount.ShouldBe(2);
    }

    [Fact]
    public void IndexKeepsFilesOfPathsTheManifestDoesNotList()
    {
        var id = Guid.NewGuid();

        using var zip = SaveZip(archive => Add(archive, $"Saves/{id}/legacy.sav", "x"));

        var index = SaveArchiveIndex.Read(zip);

        index.Paths.Single().Id.ShouldBe(id);
        index.Paths.Single().Files.Single().Path.ShouldBe("legacy.sav");
    }

    [Fact]
    public void IndexOfAnythingButAZipThrows() =>
        Should.Throw<InvalidDataException>(() => SaveArchiveIndex.Read(new MemoryStream(Encoding.UTF8.GetBytes("not a zip"))));

    [Theory]
    [InlineData("/api/Saves/Game/9a1f1e4e-9b2c-4d7e-8f50-1b2c3d4e5f60/Latest/Download", true)]
    [InlineData("/API/saves/game/9a1f1e4e-9b2c-4d7e-8f50-1b2c3d4e5f60/latest/download/", true)]
    [InlineData("/api/Saves/Game/9a1f1e4e-9b2c-4d7e-8f50-1b2c3d4e5f60/Latest", false)]
    [InlineData("/api/Saves/Game/not-a-guid/Latest/Download", false)]
    [InlineData("/api/Saves/9a1f1e4e-9b2c-4d7e-8f50-1b2c3d4e5f60/Download", false)]
    public void LatestDownloadIsRecognised(string path, bool expected)
    {
        LapisSaveHeaderStartupFilter.TryGetLatestDownloadGameId(new PathString(path), out var gameId).ShouldBe(expected);

        if (expected)
            gameId.ShouldBe(Guid.Parse("9a1f1e4e-9b2c-4d7e-8f50-1b2c3d4e5f60"));
    }

    [Theory]
    [InlineData("  Living Room PC ", "Living Room PC")]
    [InlineData("Deck\u0000\u0007", "Deck")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void DeviceNamesAreCleaned(string? name, string? expected) =>
        ClientDeviceService.CleanName(name).ShouldBe(expected);

    [Fact]
    public void LongDeviceNamesAreClipped() =>
        ClientDeviceService.CleanName(new string('a', 500))!.Length.ShouldBe(128);

    [Fact]
    public void DeviceHeadersAreRead()
    {
        var context = new DefaultHttpContext();
        var id = Guid.NewGuid();
        context.Request.Headers["X-Lapis-Device-Id"] = id.ToString();
        context.Request.Headers["X-Lapis-Device-Name"] = Uri.EscapeDataString("Yasir's ThinkPad ✓");
        context.Request.Headers["X-Lapis-Device-OS"] = "Linux (SteamOS 3.6)";

        var request = ClientDeviceService.ReadHeaders(context)!;

        request.DeviceId.ShouldBe(id);
        request.Name.ShouldBe("Yasir's ThinkPad ✓");
        request.Os.ShouldBe("Linux (SteamOS 3.6)");

        ClientDeviceService.ReadHeaders(new DefaultHttpContext()).ShouldBeNull();
    }

    [Fact]
    public void ConfigPathsAreValidated()
    {
        GameConfigPathService.Validate([new GameConfigPathInfo { Path = @"%APPDATA%\Game\settings.ini", Type = "file", Platforms = "Windows, Linux" }]).ShouldBeEmpty();

        var errors = GameConfigPathService.Validate(
        [
            new GameConfigPathInfo { Path = " " },
            new GameConfigPathInfo { Path = "x", Type = "Folder" },
            new GameConfigPathInfo { Path = "y", Platforms = "Amiga" },
        ]).ToList();

        errors.Count.ShouldBe(3);
    }
}
