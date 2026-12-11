using Lapis.Launcher.Records.Import;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Lapis.Launcher.Records.Tests;

/// <summary>A records.db (and room for the retired LANCommander.db and lapis.db) in a folder of its own.</summary>
public sealed class RecordsFixture : IAsyncDisposable
{
    public RecordsFixture()
    {
        Directory.CreateDirectory(Folder);
        Contexts = new Factory(new DbContextOptionsBuilder<LapisRecordsContext>().UseSqlite(LapisRecordsContext.ConnectionString(RecordsPath)).Options);
        Store = new GameRecordStore(Contexts);
        Importer = new LegacyDatabaseImporter(Contexts);
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "lapis-records-" + Guid.NewGuid().ToString("N"));
    public string RecordsPath => Path.Combine(Folder, LapisRecordsContext.FileName);
    public string LegacyPath => Path.Combine(Folder, LegacyDatabaseImporter.FileName);
    public string LapisDbPath => Path.Combine(Folder, LapisDbImporter.FileName);
    public string MediaFolder => Path.Combine(Folder, "Media");

    public IDbContextFactory<LapisRecordsContext> Contexts { get; }
    public GameRecordStore Store { get; }
    public LegacyDatabaseImporter Importer { get; }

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
