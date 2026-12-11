using System.Text.Json;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Records.Import;

/// <summary>
/// Brings the retired <c>LANCommander.db</c> into records.db once: every game (with its metadata, taxonomy,
/// media, install, options, play sessions and library membership), the server's tools and their installs, and
/// the server users it knew. Reads the file directly (its EF model is gone), never writes it. Idempotent: games
/// are found again by their binding, so a second run changes nothing, and a successful run is marked in
/// <c>Lapis_KeyValues</c> (<see cref="MarkerKey"/>) so it doesn't run again.
/// </summary>
public sealed class LegacyDatabaseImporter(IDbContextFactory<LapisRecordsContext> contexts, ILogger<LegacyDatabaseImporter>? logger = null)
{
    public const string FileName = "LANCommander.db";
    public const string MarkerKey = "migration:LANCommander.db";

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Whether a previous run finished.</summary>
    public async Task<bool> IsImportedAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.KeyValues.AnyAsync(k => k.Key == MarkerKey, cancellationToken);
    }

    /// <summary>
    /// Imports <paramref name="legacyPath"/> under the server <paramref name="serverKey"/> (the server it was a
    /// copy of), unless it was imported before or doesn't exist. Cached media files are looked for in
    /// <paramref name="mediaFolder"/> (<c>{FileId}-{Crc32}</c>).
    /// </summary>
    public async Task<LibrarySyncResult> ImportOnceAsync(string legacyPath, string serverKey, string? mediaFolder, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (!File.Exists(legacyPath) || await IsImportedAsync(cancellationToken))
                return LibrarySyncResult.Empty;

            var result = await ImportCoreAsync(legacyPath, ServerCatalogWriter.NormalizeServerKey(serverKey), mediaFolder, cancellationToken);

            if (result.Failed == 0)
            {
                await using var context = await contexts.CreateDbContextAsync(cancellationToken);
                context.KeyValues.Add(new KeyValueEntry { Key = MarkerKey, Value = JsonSerializer.Serialize(new { serverKey, result.Seen, on = DateTime.UtcNow }), UpdatedOn = DateTime.UtcNow.ToString("O") });
                await context.SaveChangesAsync(cancellationToken);
            }

            _logger.LogInformation("[Records] Imported {File} for {Server}: {Result}", FileName, serverKey, result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LibrarySyncResult> ImportCoreAsync(string legacyPath, string serverKey, string? mediaFolder, CancellationToken cancellationToken)
    {
        LegacyData data;

        using (var connection = LegacySqlite.OpenReadOnly(legacyPath))
            data = LegacyData.Read(new LegacySqlite(connection));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var result = LibrarySyncResult.Empty;

        // A fixed order, so games whose titles slug alike get the same -2, -3... on every machine and every run
        foreach (var game in data.Games.OrderBy(g => g.String("Title") ?? "", StringComparer.Ordinal).ThenBy(g => g.Guid("Id")))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (game.Guid("Id") is not Guid id)
                continue;

            try
            {
                result += LibrarySyncResult.For(await ImportGameAsync(data, game, id, serverKey, mediaFolder, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result += LibrarySyncResult.OneFailed;
                _logger.LogWarning(ex, "[Records] Couldn't import {Title} ({GameId}) from {File}", game.String("Title"), id, FileName);
            }
        }

        await ImportToolsAsync(data, serverKey, cancellationToken);
        await ImportUsersAsync(data, serverKey, cancellationToken);

        return result;
    }

    private async Task<RecordOutcome> ImportGameAsync(LegacyData data, LegacySqlite.Row game, Guid id, string serverKey, string? mediaFolder, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var now = DateTime.UtcNow;

        var document = new ServerGameDocument
        {
            ServerKey = serverKey,
            ServerGameId = id,
            Title = game.String("Title") ?? "",
            SortTitle = game.String("SortTitle"),
            Description = game.String("Description"),
            Notes = game.String("Notes"),
            ReleasedOn = game.Date("ReleasedOn"),
            Singleplayer = game.Bool("Singleplayer"),
            GameType = EnumName<GameType>(game.Int("Type")) ?? nameof(GameType.MainGame),
            InstallTo = EnumName<GameInstallLocation>(game.Int("InstallTo")) ?? nameof(GameInstallLocation.OwnDirectory),
            ShowInLibrary = game.Bool("ShowInLibrary", true),
            BaseGameId = game.Guid("BaseGameId"),
            LatestVersion = game.String("LatestVersion"),
            LatestVersionId = game.Guid("LatestVersionId"),
            OptionSchema = game.String("OptionSchema"),
            ExternalIds = data.ExternalIds.GetValueOrDefault(id, []),
            Modes = data.Modes.GetValueOrDefault(id, []),
            Taxonomy = data.Taxonomy(id),
            Engine = game.Guid("EngineId") is Guid engine ? data.Engines.GetValueOrDefault(engine) : null,
            Redistributables = data.Redistributables.GetValueOrDefault(id, []),
            InLibrary = data.LibraryGames.Contains(id),
            ServerCreatedOn = game.Date("CreatedOn"),
            ServerUpdatedOn = game.Date("UpdatedOn"),
            ImportedOn = game.Date("ImportedOn") ?? now,
        };

        var resolved = await ServerCatalogWriter.ResolveAsync(context, document, now, _logger, cancellationToken);
        var record = resolved.Record;

        await ServerCatalogWriter.ApplyGameAsync(context, resolved, document, now, cancellationToken);

        var media = data.Media.GetValueOrDefault(id, [])
            .Select(m => m with { LocalPath = LocalMediaPath(mediaFolder, m) })
            .ToList();

        await ServerCatalogWriter.ApplyMediaAsync(context, record, media, now, cancellationToken);

        var installed = game.Bool("Installed") && !string.IsNullOrWhiteSpace(game.String("InstallDirectory"));
        var install = new InstallDocument(
            installed,
            game.String("InstallDirectory"),
            game.String("InstalledVersion"),
            game.Guid("InstalledVersionId"),
            game.Date("InstalledOn"),
            game.Bool("AutoUpdate", true),
            game.String("Options"),
            game.String("RedistributableOptions"));

        // An earlier adoption may have put the base layer there already; it's kept, never moved by this import
        await ServerCatalogWriter.ApplyInstallAsync(context, record, install, ownFolder: document.InstallTo != nameof(GameInstallLocation.BaseGameDirectory), now, cancellationToken);

        if (installed)
            ApplyManifestSavePaths(context, record, install.InstallDirectory!, id);

        await ImportSessionsAsync(context, record, data.Sessions.GetValueOrDefault(id, []), cancellationToken);

        return await RecordReconciler.SaveAsync(context, resolved, now, cancellationToken);
    }

    private static async Task ImportSessionsAsync(LapisRecordsContext context, GameRecord record, List<LegacySqlite.Row> sessions, CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
            return;

        var ids = sessions.Select(s => s.Guid("Id")).OfType<Guid>().ToList();
        var known = (await context.LocalPlaySessions
                .Where(s => s.ServerSessionId != null && ids.Contains(s.ServerSessionId.Value))
                .Select(s => s.ServerSessionId!.Value)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        foreach (var session in sessions)
        {
            if (session.Date("Start") is not DateTime start || session.Guid("Id") is not Guid sessionId || !known.Add(sessionId))
                continue;

            context.LocalPlaySessions.Add(new LocalPlaySession
            {
                GameRecordId = record.Id,
                StartedOn = start,
                EndedOn = session.Date("End"),
                UserId = session.Guid("UserId"),
                ServerSessionId = sessionId,
            });
        }

        await ServerCatalogWriter.RecomputeProgressionAsync(context, record, cancellationToken);
    }

    private void ApplyManifestSavePaths(LapisRecordsContext context, GameRecord record, string installDirectory, Guid gameId)
    {
        try
        {
            if (!ManifestHelper.Exists(installDirectory, gameId))
                return;

            var manifest = ManifestHelper.Read<SDK.Models.Manifest.Game>(installDirectory, gameId);

            RecordReconciler.ReplaceSource(context, record.SavePaths, ManifestSavePaths.From(manifest), PathSources.Manifest);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Records] Couldn't read the manifest of {Title} in {Folder}", record.Title, installDirectory);
        }
    }

    private async Task ImportToolsAsync(LegacyData data, string serverKey, CancellationToken cancellationToken)
    {
        if (data.Tools.Count == 0)
            return;

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var now = DateTime.UtcNow;

        foreach (var tool in data.Tools)
        {
            if (tool.Guid("Id") is not Guid toolId)
                continue;

            var row = await context.ServerTools.FirstOrDefaultAsync(t => t.ServerKey == serverKey && t.ToolId == toolId, cancellationToken);

            if (row == null)
                context.ServerTools.Add(row = new ServerTool { ServerKey = serverKey, ToolId = toolId });

            row.Name = tool.String("Name") ?? "";
            row.Description = tool.String("Description");
            row.Notes = tool.String("Notes");
            row.LatestVersion = tool.String("LatestVersion");
            row.GameIds = data.GameTools.Where(g => g.Guid("ToolId") == toolId).Select(g => g.Guid("GameId")).OfType<Guid>().Distinct().ToList();
            row.ServerCreatedOn = tool.Date("CreatedOn");
            row.ServerUpdatedOn = tool.Date("UpdatedOn");
            row.ImportedOn = tool.Date("ImportedOn") ?? now;
        }

        foreach (var gameTool in data.GameTools)
        {
            if (gameTool.Guid("GameId") is not Guid gameId || gameTool.Guid("ToolId") is not Guid toolId)
                continue;

            if (await context.GameToolInstalls.AnyAsync(t => t.ServerKey == serverKey && t.ServerGameId == gameId && t.ToolId == toolId, cancellationToken))
                continue;

            context.GameToolInstalls.Add(new GameToolInstall
            {
                ServerKey = serverKey,
                ServerGameId = gameId,
                ToolId = toolId,
                Installed = gameTool.Bool("Installed"),
                InstallDirectory = gameTool.String("InstallDirectory"),
                InstalledVersion = gameTool.String("InstalledVersion"),
                InstalledOn = gameTool.Date("InstalledOn"),
            });
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task ImportUsersAsync(LegacyData data, string serverKey, CancellationToken cancellationToken)
    {
        if (data.Users.Count == 0)
            return;

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        foreach (var user in data.Users)
        {
            if (user.Guid("Id") is not Guid userId)
                continue;

            var key = ServerUsers.Key(serverKey, userId);

            if (await context.KeyValues.AnyAsync(k => k.Key == key, cancellationToken))
                continue;

            context.KeyValues.Add(new KeyValueEntry
            {
                Key = key,
                Value = JsonSerializer.Serialize(new ServerUser(userId, user.String("UserName"), user.String("Alias")), ServerUsers.Json),
                UpdatedOn = DateTime.UtcNow.ToString("O"),
            });
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private static string? LocalMediaPath(string? folder, ServerMediaDocument media)
    {
        if (string.IsNullOrEmpty(folder))
            return null;

        var path = Path.Combine(folder, $"{media.FileId}-{media.Crc32}");
        return File.Exists(path) ? path : null;
    }

    private static string? EnumName<T>(int value) where T : struct, Enum
        => Enum.IsDefined(typeof(T), value) ? Enum.GetName(typeof(T), value) : null;

    /// <summary>LANCommander.db's tables, read once into memory and indexed by game.</summary>
    private sealed class LegacyData
    {
        public List<LegacySqlite.Row> Games { get; private init; } = [];
        public Dictionary<Guid, List<ExternalIdEntry>> ExternalIds { get; private init; } = [];
        public Dictionary<Guid, List<MultiplayerModeProfile>> Modes { get; private init; } = [];
        public Dictionary<Guid, string> Engines { get; private init; } = [];
        public Dictionary<Guid, List<NamedRef>> Redistributables { get; private init; } = [];
        public Dictionary<Guid, List<ServerMediaDocument>> Media { get; private init; } = [];
        public Dictionary<Guid, List<LegacySqlite.Row>> Sessions { get; private init; } = [];
        public HashSet<Guid> LibraryGames { get; private init; } = [];
        public List<LegacySqlite.Row> Tools { get; private init; } = [];
        public List<LegacySqlite.Row> GameTools { get; private init; } = [];
        public List<LegacySqlite.Row> Users { get; private init; } = [];

        private Dictionary<Guid, List<string>> _developers = [], _publishers = [], _genres = [], _tags = [], _platforms = [], _collections = [], _categories = [];

        public GameTaxonomy Taxonomy(Guid gameId) => new()
        {
            Developers = Sorted(_developers, gameId),
            Publishers = Sorted(_publishers, gameId),
            Genres = Sorted(_genres, gameId),
            Tags = Sorted(_tags, gameId),
            Platforms = Sorted(_platforms, gameId),
            Collections = Sorted(_collections, gameId),
            Categories = Sorted(_categories, gameId),
        };

        private static List<string> Sorted(Dictionary<Guid, List<string>> map, Guid gameId)
            => map.GetValueOrDefault(gameId, []).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

        public static LegacyData Read(LegacySqlite db)
        {
            Dictionary<Guid, string> Names(string table)
                => db.Rows(table).Where(r => r.Guid("Id") != null && !string.IsNullOrWhiteSpace(r.String("Name")))
                    .GroupBy(r => r.Guid("Id")!.Value).ToDictionary(g => g.Key, g => g.First().String("Name")!);

            Dictionary<Guid, List<string>> Join(string table, string gameColumn, string otherColumn, Dictionary<Guid, string> names)
                => db.Rows(table)
                    .Select(r => (Game: r.Guid(gameColumn), Other: r.Guid(otherColumn)))
                    .Where(p => p.Game != null && p.Other != null && names.ContainsKey(p.Other.Value))
                    .GroupBy(p => p.Game!.Value)
                    .ToDictionary(g => g.Key, g => g.Select(p => names[p.Other!.Value]).ToList());

            var companies = Names("Companies");
            var libraries = db.Rows("Libraries").Select(r => r.Guid("Id")).OfType<Guid>().ToHashSet();

            return new LegacyData
            {
                Games = db.Rows("Games"),
                ExternalIds = db.Rows("GameExternalIds")
                    .Where(r => r.Guid("GameId") != null && !string.IsNullOrWhiteSpace(r.String("Provider")))
                    .GroupBy(r => r.Guid("GameId")!.Value)
                    .ToDictionary(g => g.Key, g => g.Select(r => new ExternalIdEntry(r.String("Provider")!, r.String("ExternalId") ?? "")).ToList()),
                Modes = db.Rows("MultiplayerModes")
                    .Where(r => r.Guid("GameId") != null)
                    .GroupBy(r => r.Guid("GameId")!.Value)
                    .ToDictionary(g => g.Key, g => g.Select(r => new MultiplayerModeProfile(
                        EnumName<MultiplayerType>(r.Int("Type")) ?? r.Int("Type").ToString(),
                        EnumName<NetworkProtocol>(r.Int("NetworkProtocol")) ?? r.Int("NetworkProtocol").ToString(),
                        r.Int("MinPlayers"), r.Int("MaxPlayers"), r.Int("Spectators"), r.String("Description"))).ToList()),
                Engines = Names("Engines"),
                Media = db.Rows("Media")
                    .Where(r => r.Guid("GameId") != null && r.Guid("Id") != null)
                    .GroupBy(r => r.Guid("GameId")!.Value)
                    .ToDictionary(g => g.Key, g => g.Select(r => new ServerMediaDocument(
                        r.Guid("Id")!.Value,
                        r.Guid("FileId") ?? Guid.Empty,
                        EnumName<MediaType>(r.Int("Type")) ?? "Other",
                        r.String("Name"),
                        r.String("SourceUrl"),
                        r.String("MimeType"),
                        r.String("Crc32"),
                        r.Int("SortOrder"),
                        r.Date("CreatedOn") ?? DateTime.UtcNow,
                        r.Date("UpdatedOn") ?? DateTime.UtcNow)).ToList()),
                Sessions = db.Rows("PlaySessions")
                    .Where(r => r.Guid("GameId") != null)
                    .GroupBy(r => r.Guid("GameId")!.Value)
                    .ToDictionary(g => g.Key, g => g.ToList()),
                LibraryGames = db.Rows("LibraryGame")
                    .Where(r => r.Guid("LibraryId") is Guid l && libraries.Contains(l))
                    .Select(r => r.Guid("GameId")).OfType<Guid>().ToHashSet(),
                Tools = db.Rows("Tools"),
                GameTools = db.Rows("GameTool"),
                Users = db.Rows("Users"),
                _developers = Join("GameDeveloper", "GameId", "DeveloperId", companies),
                _publishers = Join("GamePublisher", "GameId", "PublisherId", companies),
                _genres = Join("GameGenre", "GamesId", "GenresId", Names("Genres")),
                _tags = Join("GameTag", "GamesId", "TagsId", Names("Tags")),
                _platforms = Join("GamePlatform", "GamesId", "PlatformsId", Names("Platforms")),
                _collections = Join("CollectionGame", "GameId", "CollectionId", Names("Collections")),
                _categories = Join("CategoryGame", "GamesId", "CategoriesId", Names("Categories")),
            }.WithRedistributables(db);
        }

        private LegacyData WithRedistributables(LegacySqlite db)
        {
            var names = db.Rows("Redistributables").Where(r => r.Guid("Id") != null)
                .ToDictionary(r => r.Guid("Id")!.Value, r => r.String("Name") ?? "");

            foreach (var group in db.Rows("GameRedistributable")
                         .Select(r => (Game: r.Guid("GameId"), Redist: r.Guid("RedistributableId")))
                         .Where(p => p.Game != null && p.Redist != null)
                         .GroupBy(p => p.Game!.Value))
            {
                Redistributables[group.Key] = group
                    .Select(p => new NamedRef(p.Redist!.Value, names.GetValueOrDefault(p.Redist!.Value, "")))
                    .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            return this;
        }
    }
}

/// <summary>Save paths from a server install manifest, as record entries.</summary>
public static class ManifestSavePaths
{
    public static List<GameSavePath> From(SDK.Models.Manifest.Game? manifest)
        => (manifest?.SavePaths ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => new GameSavePath
            {
                Path = p.Path,
                Type = p.Type == SavePathType.Registry ? GamePathType.Registry : GamePathType.File,
                WorkingDirectory = string.IsNullOrWhiteSpace(p.WorkingDirectory) ? null : p.WorkingDirectory,
                IsRegex = p.IsRegex,
                Platforms = p.Platforms == default ? null : p.Platforms.ToString(),
                Source = PathSources.Manifest,
            })
            .ToList();
}

/// <summary>A server user this launcher has seen (for names and avatars), kept in <c>Lapis_KeyValues</c>.</summary>
public sealed record ServerUser(Guid Id, string? UserName, string? Alias, Guid? AvatarFileId = null, string? AvatarCrc32 = null);

public static class ServerUsers
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Key(string serverKey, Guid userId) => $"server-users:{ServerCatalogWriter.NormalizeServerKey(serverKey)}:{userId:D}";

    public static ServerUser? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try { return JsonSerializer.Deserialize<ServerUser>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static string Serialize(ServerUser user) => JsonSerializer.Serialize(user, Json);
}
