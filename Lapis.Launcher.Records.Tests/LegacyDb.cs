using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Lapis.Launcher.Records.Tests;

/// <summary>
/// A synthesized <c>LANCommander.db</c>: upstream's tables with the columns the importer reads, written the way
/// EF Core's SQLite provider wrote them (Guids as uppercase text, dates without a kind, enums as integers).
/// </summary>
public sealed class LegacyDb : IDisposable
{
    private static readonly string[] Schema =
    [
        "CREATE TABLE Games (Id TEXT PRIMARY KEY, Title TEXT, SortTitle TEXT, Description TEXT, Notes TEXT, ReleasedOn TEXT, Singleplayer INTEGER NOT NULL DEFAULT 0, Type INTEGER NOT NULL DEFAULT 0, InstallTo INTEGER NOT NULL DEFAULT 0, ShowInLibrary INTEGER NOT NULL DEFAULT 1, BaseGameId TEXT, LatestVersion TEXT, LatestVersionId TEXT, OptionSchema TEXT, EngineId TEXT, CreatedOn TEXT, UpdatedOn TEXT, ImportedOn TEXT, Installed INTEGER NOT NULL DEFAULT 0, InstallDirectory TEXT, InstalledVersion TEXT, InstalledVersionId TEXT, InstalledOn TEXT, AutoUpdate INTEGER NOT NULL DEFAULT 1, Options TEXT, RedistributableOptions TEXT)",
        "CREATE TABLE GameExternalIds (Id TEXT PRIMARY KEY, GameId TEXT, Provider TEXT, ExternalId TEXT)",
        "CREATE TABLE MultiplayerModes (Id TEXT PRIMARY KEY, GameId TEXT, Type INTEGER, NetworkProtocol INTEGER, MinPlayers INTEGER, MaxPlayers INTEGER, Spectators INTEGER, Description TEXT)",
        "CREATE TABLE Engines (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Companies (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Genres (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Tags (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Platforms (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Collections (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE Categories (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE GameDeveloper (GameId TEXT, DeveloperId TEXT)",
        "CREATE TABLE GamePublisher (GameId TEXT, PublisherId TEXT)",
        "CREATE TABLE GameGenre (GamesId TEXT, GenresId TEXT)",
        "CREATE TABLE GameTag (GamesId TEXT, TagsId TEXT)",
        "CREATE TABLE GamePlatform (GamesId TEXT, PlatformsId TEXT)",
        "CREATE TABLE CollectionGame (GameId TEXT, CollectionId TEXT)",
        "CREATE TABLE CategoryGame (GamesId TEXT, CategoriesId TEXT)",
        "CREATE TABLE Media (Id TEXT PRIMARY KEY, GameId TEXT, FileId TEXT, Type INTEGER, Name TEXT, SourceUrl TEXT, MimeType TEXT, Crc32 TEXT, SortOrder INTEGER NOT NULL DEFAULT 0, CreatedOn TEXT, UpdatedOn TEXT)",
        "CREATE TABLE PlaySessions (Id TEXT PRIMARY KEY, GameId TEXT, UserId TEXT, Start TEXT, End TEXT)",
        "CREATE TABLE Libraries (Id TEXT PRIMARY KEY, UserId TEXT)",
        "CREATE TABLE LibraryGame (LibraryId TEXT, GameId TEXT)",
        "CREATE TABLE Tools (Id TEXT PRIMARY KEY, Name TEXT, Description TEXT, Notes TEXT, LatestVersion TEXT, CreatedOn TEXT, UpdatedOn TEXT, ImportedOn TEXT)",
        "CREATE TABLE GameTool (GameId TEXT, ToolId TEXT, Installed INTEGER NOT NULL DEFAULT 0, InstallDirectory TEXT, InstalledVersion TEXT, InstalledOn TEXT)",
        "CREATE TABLE Users (Id TEXT PRIMARY KEY, UserName TEXT, Alias TEXT)",
        "CREATE TABLE Redistributables (Id TEXT PRIMARY KEY, Name TEXT)",
        "CREATE TABLE GameRedistributable (GameId TEXT, RedistributableId TEXT)",
    ];

    private readonly SqliteConnection _connection;

    public LegacyDb(string path)
    {
        Path = path;
        _connection = new SqliteConnection($"Data Source={path};Pooling=False");
        _connection.Open();

        foreach (var statement in Schema)
            Execute(statement);
    }

    public string Path { get; }

    /// <summary>Adds a row; values are converted the way EF Core stored them.</summary>
    public void Insert(string table, params (string Column, object? Value)[] values)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"INSERT INTO \"{table}\" ({string.Join(", ", values.Select(v => $"\"{v.Column}\""))}) VALUES ({string.Join(", ", values.Select((_, i) => $"$p{i}"))})";

        for (var i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue($"$p{i}", Store(values[i].Value));

        command.ExecuteNonQuery();
    }

    public Guid AddGame(string title, string? steam = null, string? gog = null, int type = 0, int installTo = 0, bool showInLibrary = true,
        string? installDirectory = null, string? version = "1.0", string? options = null)
    {
        var id = Guid.NewGuid();

        Insert("Games",
            ("Id", id), ("Title", title), ("Type", type), ("InstallTo", installTo), ("ShowInLibrary", showInLibrary),
            ("Installed", installDirectory != null), ("InstallDirectory", installDirectory),
            ("InstalledVersion", installDirectory != null ? version : null), ("Options", options),
            ("CreatedOn", new DateTime(2025, 1, 2, 3, 4, 5)), ("UpdatedOn", new DateTime(2025, 6, 1)));

        if (steam != null)
            Insert("GameExternalIds", ("Id", Guid.NewGuid()), ("GameId", id), ("Provider", "Steam"), ("ExternalId", steam));

        if (gog != null)
            Insert("GameExternalIds", ("Id", Guid.NewGuid()), ("GameId", id), ("Provider", "GOG"), ("ExternalId", gog));

        return id;
    }

    public Guid AddNamed(string table, string name)
    {
        var id = Guid.NewGuid();
        Insert(table, ("Id", id), ("Name", name));
        return id;
    }

    public void AddSession(Guid gameId, DateTime start, DateTime? end, Guid? id = null)
        => Insert("PlaySessions", ("Id", id ?? Guid.NewGuid()), ("GameId", gameId), ("UserId", Guid.NewGuid()), ("Start", start), ("End", end));

    public List<string> Tables()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";

        var tables = new List<string>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
            tables.Add(reader.GetString(0));

        return tables;
    }

    public void Dispose()
    {
        _connection.Dispose();
        SqliteConnection.ClearPool(_connection);
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object Store(object? value) => value switch
    {
        null => DBNull.Value,
        Guid g => g.ToString("D").ToUpperInvariant(),
        bool b => b ? 1 : 0,
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        Enum e => Convert.ToInt32(e, CultureInfo.InvariantCulture),
        _ => value,
    };
}
