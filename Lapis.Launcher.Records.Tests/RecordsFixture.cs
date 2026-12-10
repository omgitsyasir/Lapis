using Lapis.Launcher.Data;
using Lapis.Launcher.Records;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Records.Tests;

/// <summary>A records.db and an upstream LANCommander.db (with its real migrations), in a folder of their own.</summary>
public sealed class RecordsFixture : IAsyncDisposable
{
    public RecordsFixture()
    {
        Directory.CreateDirectory(Folder);
        Contexts = new Factory(new DbContextOptionsBuilder<LapisRecordsContext>().UseSqlite(LapisRecordsContext.ConnectionString(RecordsPath)).Options);
        Store = new GameRecordStore(Contexts);
        Adopter = new LegacyGameAdopter(Contexts);
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "lapis-records-" + Guid.NewGuid().ToString("N"));
    public string RecordsPath => Path.Combine(Folder, LapisRecordsContext.FileName);
    public string LegacyPath => Path.Combine(Folder, "LANCommander.db");

    public IDbContextFactory<LapisRecordsContext> Contexts { get; }
    public GameRecordStore Store { get; }
    public LegacyGameAdopter Adopter { get; }

    public DatabaseContext OpenLegacy()
        => new(NullLoggerFactory.Instance, new DbContextOptionsBuilder<DatabaseContext>().UseSqlite($"Data Source={LegacyPath};Pooling=False").Options);

    public async Task<DatabaseContext> CreateLegacyAsync()
    {
        var legacy = OpenLegacy();
        await legacy.Database.MigrateAsync();
        return legacy;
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
