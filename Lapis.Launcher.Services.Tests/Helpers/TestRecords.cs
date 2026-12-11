using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Manifest = Lapis.SDK.Models.Manifest;

namespace Lapis.Launcher.Services.Tests.Helpers;

/// <summary>A records.db of its own, with the launcher's game store over it, as the services use it.</summary>
public sealed class TestRecords : IAsyncDisposable
{
    public const string Server = "http://server.lan:1337";

    public TestRecords(string server = Server)
    {
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(MediaFolder);
        Contexts = new Factory(new DbContextOptionsBuilder<LapisRecordsContext>().UseSqlite(LapisRecordsContext.ConnectionString(Path.Combine(Folder, LapisRecordsContext.FileName))).Options);
        Records = new GameRecordStore(Contexts);
        ServerKey = new FixedServerKeySource(server);
        Store = new LauncherGameStore(Contexts, Records, ServerKey);
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "lapis-services-" + Guid.NewGuid().ToString("N"));
    public string MediaFolder => Path.Combine(Folder, "Media");

    public IDbContextFactory<LapisRecordsContext> Contexts { get; }
    public GameRecordStore Records { get; }
    public FixedServerKeySource ServerKey { get; }
    public LauncherGameStore Store { get; }

    /// <summary>A server game as the library sync imports it.</summary>
    public async Task<Legacy.Game> ImportAsync(Manifest.Game manifest, bool? inLibrary = true)
    {
        await Store.ImportServerGameAsync(manifest, inLibrary, MediaFolder);
        return (await Store.GetAsync(manifest.Id))!;
    }

    public Task<Legacy.Game> ImportAsync(string title, Guid? id = null, Action<Manifest.Game>? configure = null, bool? inLibrary = true)
    {
        var manifest = new Manifest.Game { Id = id ?? Guid.NewGuid(), Title = title, SortTitle = title, Type = SDK.Enums.GameType.MainGame };
        configure?.Invoke(manifest);
        return ImportAsync(manifest, inLibrary);
    }

    public string InstallFolder(string name)
    {
        var path = Path.Combine(Folder, "Games", name);
        Directory.CreateDirectory(path);
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        await Task.Yield();

        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Factory(DbContextOptions<LapisRecordsContext> options) : IDbContextFactory<LapisRecordsContext>
    {
        public LapisRecordsContext CreateDbContext() => new(options);
    }
}
