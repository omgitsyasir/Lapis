using System.Security.Cryptography;
using System.Text;
using Lapis.Launcher.Legacy;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Import;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services.Catalog;

/// <summary>
/// The launcher's games as its services and views see them (<see cref="Game"/> and friends), read from and written
/// to <c>records.db</c>. A game's <see cref="BaseModel.Id"/> is the active server's game id when that server has it,
/// else its record's id, so everything keyed by server ids (installs, manifests, the server's APIs) keeps working
/// and a record-only game is addressed by its record. Every call opens its own context: callers hold DTOs, never
/// tracked entities.
/// </summary>
public sealed class LauncherGameStore(
    IDbContextFactory<LapisRecordsContext> contexts,
    GameRecordStore records,
    IServerKeySource serverKey,
    ILogger<LauncherGameStore>? logger = null)
{
    public string ServerKey => ServerCatalogWriter.NormalizeServerKey(serverKey.Current);

    private async Task<LapisRecordsContext> OpenAsync(CancellationToken cancellationToken)
    {
        if (!records.IsMigrated)
            await records.MigrateAsync(cancellationToken).ConfigureAwait(false);

        return await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
    }

    #region Reading games

    /// <summary>A game by its id (the active server's game id, else a record id), with its addons.</summary>
    public async Task<Game?> GetAsync(Guid id, bool withDependents = true, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var record = await FindRecordAsync(context, id, cancellationToken);

        if (record == null)
            return null;

        var key = ServerKey;
        var tools = await ToolsForAsync(context, key, [record], cancellationToken);
        var game = ToGame(record, key, tools);

        if (withDependents && game.FromServer)
            game.DependentGames = await DependentsAsync(context, key, game.Id, tools, cancellationToken);

        return game;
    }

    /// <summary>Every game, mapped for the active server, that <paramref name="predicate"/> keeps.</summary>
    public async Task<List<Game>> ListAsync(Func<Game, bool>? predicate = null, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var all = await GameRecordStore.WithChildren(context.GameRecords.AsNoTracking()).AsSplitQuery().ToListAsync(cancellationToken);
        var key = ServerKey;
        var tools = await ToolsForAsync(context, key, all, cancellationToken);
        var games = all.Select(r => ToGame(r, key, tools)).ToList();

        // Addons of each server game, for the views that show them with it
        var byBase = games.Where(g => g.FromServer && g.BaseGameId is Guid b && b != g.Id)
            .GroupBy(g => g.BaseGameId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var game in games.Where(g => g.FromServer))
            game.DependentGames = byBase.TryGetValue(game.Id, out var addons) ? addons : [];

        return predicate == null ? games : games.Where(predicate).ToList();
    }

    /// <summary>
    /// The games the library shows: not hidden (addons into a base game's folder), and either in the player's
    /// library on the active server, installed here, or from no server at all (this computer's folders, stores).
    /// </summary>
    public Task<List<Game>> ListLibraryAsync(CancellationToken cancellationToken = default)
        => ListAsync(IsLibraryGame, cancellationToken);

    public static bool IsLibraryGame(Game game)
        => !game.Hidden && (game.FromServer ? game.InLibrary || game.Installed : game.Installed || !game.BoundToAnyServer);

    private async Task<GameRecord?> FindRecordAsync(LapisRecordsContext context, Guid id, CancellationToken cancellationToken)
    {
        var key = ServerKey;

        var recordId = await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && e.ServerGameId == id)
            .Select(e => (Guid?)e.GameRecordId)
            .FirstOrDefaultAsync(cancellationToken) ?? id;

        return await GameRecordStore.WithChildren(context.GameRecords.AsNoTracking())
            .AsSplitQuery()
            .FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);
    }

    private async Task<List<Game>> DependentsAsync(LapisRecordsContext context, string key, Guid serverGameId, IReadOnlyList<ServerTool> tools, CancellationToken cancellationToken)
    {
        var ids = await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && e.BaseGameId == serverGameId && e.ServerGameId != serverGameId)
            .Select(e => e.GameRecordId)
            .ToListAsync(cancellationToken);

        if (ids.Count == 0)
            return [];

        var addons = await GameRecordStore.WithChildren(context.GameRecords.AsNoTracking())
            .AsSplitQuery()
            .Where(r => ids.Contains(r.Id))
            .ToListAsync(cancellationToken);

        return addons.Select(r => ToGame(r, key, tools)).ToList();
    }

    private static async Task<List<ServerTool>> ToolsForAsync(LapisRecordsContext context, string key, IReadOnlyCollection<GameRecord> list, CancellationToken cancellationToken)
    {
        if (key.Length == 0 || !list.Any(r => r.ServerEntries.Any(e => e.ServerKey == key)))
            return [];

        return await context.ServerTools.AsNoTracking().Where(t => t.ServerKey == key).ToListAsync(cancellationToken);
    }

    #endregion

    #region Mapping

    /// <summary>The view shape of a record, for the server <paramref name="key"/> (empty: no server).</summary>
    public static Game ToGame(GameRecord record, string key, IReadOnlyList<ServerTool>? tools = null)
    {
        var entry = key.Length == 0 ? null : record.ServerEntries.FirstOrDefault(e => e.ServerKey == key);
        var install = record.Installation;
        var baseLayer = record.BaseLayer;
        var metadata = record.Metadata;
        var taxonomy = metadata?.Taxonomy ?? new GameTaxonomy();

        var installDirectory = install?.InstallDirectory ?? (install == null || entry == null ? baseLayer?.RootPath : null);
        var id = entry?.ServerGameId ?? record.Id;

        var game = new Game
        {
            Id = id,
            RecordId = record.Id,
            CanonicalId = record.CanonicalId,
            FromServer = entry != null,
            InLibrary = entry?.InLibrary ?? false,
            Hidden = record.Hidden,
            BoundToAnyServer = record.SourceBindings.Any(b => b.Provider == SourceProviders.LapisServer),
            Title = record.Title,
            SortTitle = record.SortTitle,
            Description = metadata?.Description,
            Notes = metadata?.Notes,
            ReleasedOn = metadata?.ReleasedOn,
            Installed = !string.IsNullOrWhiteSpace(installDirectory),
            InstallDirectory = installDirectory,
            InstalledVersion = install?.InstalledVersion ?? (install == null ? baseLayer?.Version : null),
            InstalledVersionId = install?.InstalledVersionId,
            InstalledOn = install?.InstalledOn,
            AutoUpdate = install?.AutoUpdate ?? true,
            Options = install?.Options,
            RedistributableOptions = install?.RedistributableOptions,
            LatestVersion = entry?.LatestVersion,
            LatestVersionId = entry?.LatestVersionId,
            OptionSchema = entry?.OptionSchema,
            Type = Enum.TryParse<GameType>(entry?.GameType, out var type) ? type : GameType.MainGame,
            InstallTo = Enum.TryParse<GameInstallLocation>(entry?.InstallTo, out var installTo) ? installTo : GameInstallLocation.OwnDirectory,
            ShowInLibrary = entry?.ShowInLibrary ?? true,
            BaseGameId = entry?.BaseGameId,
            Singleplayer = record.MultiplayerProfile?.Singleplayer ?? false,
            PlaytimeSeconds = record.ProgressionState?.PlaytimeSeconds ?? 0,
            LastPlayedOn = record.ProgressionState?.LastPlayedOn,
            CreatedOn = entry?.ServerCreatedOn ?? record.CreatedOn,
            UpdatedOn = entry?.ServerUpdatedOn ?? record.UpdatedOn,
            ImportedOn = entry?.ImportedOn ?? record.UpdatedOn,
        };

        game.ExternalIds = ExternalIdsOf(record, entry).Select(e => new GameExternalId
        {
            Id = NameId("external", e.Provider + ":" + e.ExternalId),
            GameId = id,
            Provider = e.Provider,
            ExternalId = e.ExternalId,
        }).ToList();

        game.MultiplayerModes = (record.MultiplayerProfile?.Modes ?? []).Select((m, i) => new MultiplayerMode
        {
            Id = NameId("mode", $"{record.Id}/{i}"),
            GameId = id,
            Type = Enum.TryParse<MultiplayerType>(m.Type, out var mt) ? mt : default,
            NetworkProtocol = Enum.TryParse<NetworkProtocol>(m.Protocol, out var np) ? np : default,
            Description = m.Description,
            MinPlayers = m.MinPlayers,
            MaxPlayers = m.MaxPlayers,
            Spectators = m.Spectators,
        }).ToList();

        if (!string.IsNullOrWhiteSpace(metadata?.Engine))
        {
            game.Engine = new Engine { Id = NameId("engine", metadata.Engine), Name = metadata.Engine };
            game.EngineId = game.Engine.Id;
        }

        game.Genres = taxonomy.Genres.Select(n => new Genre { Id = NameId("genre", n), Name = n }).ToList();
        game.Tags = taxonomy.Tags.Select(n => new Tag { Id = NameId("tag", n), Name = n }).ToList();
        game.Platforms = taxonomy.Platforms.Select(n => new Platform { Id = NameId("platform", n), Name = n }).ToList();
        game.Collections = taxonomy.Collections.Select(n => new Collection { Id = NameId("collection", n), Name = n }).ToList();
        game.Categories = taxonomy.Categories.Select(n => new Category { Id = NameId("category", n), Name = n }).ToList();
        game.Developers = taxonomy.Developers.Select(n => new Company { Id = NameId("company", n), Name = n }).ToList();
        game.Publishers = taxonomy.Publishers.Select(n => new Company { Id = NameId("company", n), Name = n }).ToList();

        game.Redistributables = (entry?.Redistributables ?? []).Select(r => new Redistributable { Id = r.Id, Name = r.Name }).ToList();

        game.Media = record.Artwork
            .OrderBy(a => a.SortOrder)
            .Select(a => ToMedia(a, id))
            .ToList();

        if (entry != null && tools != null)
        {
            game.Tools = tools.Where(t => t.GameIds.Contains(entry.ServerGameId)).Select(ToTool).ToList();
        }

        return game;
    }

    private static IEnumerable<ExternalIdEntry> ExternalIdsOf(GameRecord record, ServerCatalogEntry? entry)
    {
        if (entry != null && entry.ExternalIds.Count > 0)
            return entry.ExternalIds;

        var identity = record.Identity;

        return identity.Namespace switch
        {
            GameIdentity.Steam => [new ExternalIdEntry("Steam", identity.Key)],
            GameIdentity.Gog => [new ExternalIdEntry("GOG", identity.Key)],
            _ => [],
        };
    }

    public static Media ToMedia(GameArtwork artwork, Guid gameId) => new()
    {
        Id = artwork.ServerMediaId ?? artwork.Id,
        FileId = artwork.FileId ?? artwork.Id,
        Crc32 = artwork.Crc32 ?? "",
        Name = artwork.Name,
        Type = MediaTypeOf(artwork),
        SourceUrl = artwork.RemoteUrl,
        MimeType = artwork.MimeType,
        SortOrder = artwork.SortOrder,
        LocalPath = artwork.LocalPath,
        GameId = gameId,
        CreatedOn = artwork.CreatedOn,
        UpdatedOn = artwork.UpdatedOn,
        ImportedOn = artwork.UpdatedOn,
    };

    public static MediaType MediaTypeOf(GameArtwork artwork)
    {
        if (Enum.TryParse<MediaType>(artwork.MediaType, out var type))
            return type;

        return artwork.Kind switch
        {
            "Poster" => MediaType.Cover,
            "Hero" => MediaType.Background,
            "Logo" => MediaType.Logo,
            "Icon" => MediaType.Icon,
            "Header" => MediaType.Grid,
            "Screenshot" => MediaType.Screenshot,
            "Video" => MediaType.Video,
            _ => MediaType.Screenshot,
        };
    }

    public static Tool ToTool(ServerTool tool) => new()
    {
        Id = tool.ToolId,
        Name = tool.Name,
        Description = tool.Description,
        Notes = tool.Notes,
        LatestVersion = tool.LatestVersion,
        CreatedOn = tool.ServerCreatedOn ?? tool.ImportedOn,
        UpdatedOn = tool.ServerUpdatedOn ?? tool.ImportedOn,
        ImportedOn = tool.ImportedOn,
    };

    /// <summary>A stable id for a name (genre, tag...), so filters and selections keep working across loads.</summary>
    public static Guid NameId(string kind, string name)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(kind + "\n" + name.Trim().ToLowerInvariant()));
        return new Guid(bytes);
    }

    #endregion

    #region Writing installs and options

    /// <summary>
    /// Writes a game's install and the player's choices for it (folder, versions, automatic updates, options), and
    /// those of its loaded addons. Catalog fields (title, versions offered...) are the server's, written by the
    /// library sync, and aren't touched.
    /// </summary>
    public async Task SaveInstallAsync(Game game, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var now = DateTime.UtcNow;

        foreach (var item in new[] { game }.Concat(game.DependentGames ?? []))
        {
            if (item == null)
                continue;

            var record = await FindTrackedAsync(context, item, cancellationToken);

            if (record == null)
            {
                logger?.LogWarning("No record for game {GameId}; its install wasn't saved", item.Id);
                continue;
            }

            var install = new InstallDocument(
                item.Installed,
                item.InstallDirectory,
                item.InstalledVersion,
                item.InstalledVersionId,
                item.InstalledOn,
                item.AutoUpdate,
                item.Options,
                item.RedistributableOptions);

            if (item.FromServer || record.Installation != null)
            {
                var ownFolder = !item.FromServer || item.InstallTo != GameInstallLocation.BaseGameDirectory;
                await ServerCatalogWriter.ApplyInstallAsync(context, record, install, ownFolder && item.FromServer, now, cancellationToken);
            }
            else
            {
                // A game from this computer's folders: its base layer is the folder's, kept by the library sync;
                // only the player's choices are stored
                record.Installation = new GameInstallation
                {
                    GameRecordId = record.Id,
                    State = record.BaseLayer != null ? "Installed" : "Available",
                    InstallDirectory = record.BaseLayer?.RootPath,
                    InstalledVersion = record.BaseLayer?.Version,
                    AutoUpdate = item.AutoUpdate,
                    Options = item.Options,
                    RedistributableOptions = item.RedistributableOptions,
                    UpdatedOn = now,
                };
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The player's stored game options, as saved now (not as a held DTO has them).</summary>
    public async Task<string?> GetOptionsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, id, cancellationToken);

        return await context.GameInstallations
            .Where(i => i.GameRecordId == recordId)
            .Select(i => i.Options)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<GameRecord?> FindTrackedAsync(LapisRecordsContext context, Game game, CancellationToken cancellationToken)
    {
        var recordId = game.RecordId != Guid.Empty ? game.RecordId : await RecordIdOfAsync(context, game.Id, cancellationToken);

        return await context.GameRecords
            .Include(r => r.Layers)
            .Include(r => r.Installation)
            .FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);
    }

    private async Task<Guid> RecordIdOfAsync(LapisRecordsContext context, Guid id, CancellationToken cancellationToken)
    {
        var key = ServerKey;

        return await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && e.ServerGameId == id)
            .Select(e => (Guid?)e.GameRecordId)
            .FirstOrDefaultAsync(cancellationToken) ?? id;
    }

    /// <summary>The record id behind a game id (the active server's game id, else a record id), if there's one.</summary>
    public async Task<Guid?> FindRecordIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, id, cancellationToken);

        return await context.GameRecords.AnyAsync(r => r.Id == recordId, cancellationToken) ? recordId : null;
    }

    #endregion

    #region Server catalog (library sync)

    /// <summary>When each of the server's games was last imported, by server game id.</summary>
    public async Task<Dictionary<Guid, DateTime>> GetImportedOnAsync(IEnumerable<Guid> serverGameIds, CancellationToken cancellationToken = default)
    {
        var ids = serverGameIds.ToHashSet();
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        return await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && ids.Contains(e.ServerGameId))
            .ToDictionaryAsync(e => e.ServerGameId, e => e.ImportedOn, cancellationToken);
    }

    /// <summary>Installed games whose offered version id was never stored (imported by an older launcher).</summary>
    public async Task<HashSet<Guid>> GetMissingLatestVersionIdAsync(IEnumerable<Guid> serverGameIds, CancellationToken cancellationToken = default)
    {
        var ids = serverGameIds.ToHashSet();
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        var missing = await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && ids.Contains(e.ServerGameId) && e.LatestVersionId == null)
            .Join(context.GameInstallations.Where(i => i.InstalledVersionId != null), e => e.GameRecordId, i => i.GameRecordId, (e, _) => e.ServerGameId)
            .ToListAsync(cancellationToken);

        return missing.ToHashSet();
    }

    /// <summary>
    /// Writes a server's game (from its manifest) into its record: catalog entry, metadata, multiplayer, artwork and,
    /// for an installed game, the manifest's save paths. Returns the media whose files aren't cached yet.
    /// </summary>
    public async Task<List<Media>> ImportServerGameAsync(SDK.Models.Manifest.Game manifest, bool? inLibrary, string mediaFolder, CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        if (key.Length == 0)
            throw new InvalidOperationException("No server is set up to import from");

        var now = DateTime.UtcNow;
        var document = ToDocument(manifest, key, inLibrary, now);

        await using var context = await OpenAsync(cancellationToken);

        var resolved = await ServerCatalogWriter.ResolveAsync(context, document, now, logger, cancellationToken);
        await ServerCatalogWriter.ApplyGameAsync(context, resolved, document, now, cancellationToken);

        var media = (manifest.Media ?? [])
            .Select((m, i) => new ServerMediaDocument(m.Id, m.FileId, m.Type.ToString(), m.Name, m.SourceUrl, m.MimeType, m.Crc32 ?? "", i, m.CreatedOn, m.UpdatedOn))
            .ToList();

        await ServerCatalogWriter.ApplyMediaAsync(context, resolved.Record, media, now, cancellationToken);

        // Files already cached by an earlier launcher are recorded where they are
        foreach (var art in resolved.Record.Artwork.Where(a => a.Source == ServerCatalogWriter.Source && a.FileId != null))
        {
            var path = Path.Combine(mediaFolder, $"{art.FileId}-{art.Crc32}");

            if (File.Exists(path))
                art.LocalPath = path;
        }

        await RecordReconciler.SaveAsync(context, resolved, now, cancellationToken);

        return resolved.Record.Artwork
            .Where(a => a.Source == ServerCatalogWriter.Source && a.ServerMediaId != null && (a.LocalPath == null || !File.Exists(a.LocalPath)))
            .Select(a => ToMedia(a, manifest.Id))
            .ToList();
    }

    /// <summary>Records where a server media file was cached.</summary>
    public async Task SetMediaPathAsync(Guid serverMediaId, string? localPath, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var rows = await context.GameArtwork.Where(a => a.ServerMediaId == serverMediaId).ToListAsync(cancellationToken);

        foreach (var row in rows)
            row.LocalPath = localPath;

        await context.SaveChangesAsync(cancellationToken);
    }

    public static ServerGameDocument ToDocument(SDK.Models.Manifest.Game manifest, string key, bool? inLibrary, DateTime now)
    {
        var hasBaseGame = manifest.BaseGameId != Guid.Empty || !string.IsNullOrWhiteSpace(manifest.BaseGame);
        var resolved = SDK.Helpers.GameTypeHelper.FromLegacyType(manifest.Type, hasBaseGame);
        static List<string> Names(IEnumerable<string?>? names) => (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return new ServerGameDocument
        {
            ServerKey = key,
            ServerGameId = manifest.Id,
            Title = manifest.Title ?? "",
            SortTitle = manifest.SortTitle,
            Description = manifest.Description,
            Notes = manifest.Notes,
            ReleasedOn = manifest.ReleasedOn == default ? null : manifest.ReleasedOn,
            Singleplayer = manifest.Singleplayer,
            GameType = resolved.Type.ToString(),
            InstallTo = (manifest.InstallTo ?? resolved.InstallTo).ToString(),
            ShowInLibrary = manifest.ShowInLibrary ?? resolved.ShowInLibrary,
            BaseGameId = manifest.BaseGameId == Guid.Empty ? null : manifest.BaseGameId,
            LatestVersion = manifest.Version,
            LatestVersionId = manifest.VersionId,
            OptionSchema = manifest.OptionSchema,
            ExternalIds = (manifest.ExternalIds ?? []).Where(e => !string.IsNullOrWhiteSpace(e.Provider)).Select(e => new ExternalIdEntry(e.Provider, e.ExternalId ?? "")).ToList(),
            Modes = (manifest.MultiplayerModes ?? []).Select(m => new MultiplayerModeProfile(m.Type.ToString(), m.NetworkProtocol.ToString(), m.MinPlayers, m.MaxPlayers, m.Spectators, m.Description)).ToList(),
            Taxonomy = new GameTaxonomy
            {
                Developers = Names(manifest.Developers?.Select(c => c.Name)),
                Publishers = Names(manifest.Publishers?.Select(c => c.Name)),
                Genres = Names(manifest.Genres?.Select(c => c.Name)),
                Tags = Names(manifest.Tags?.Select(c => c.Name)),
                Platforms = Names(manifest.Platforms?.Select(c => c.Name)),
                Collections = Names(manifest.Collections?.Select(c => c.Name)),
            },
            Engine = string.IsNullOrWhiteSpace(manifest.Engine?.Name) ? null : manifest.Engine.Name,
            Redistributables = (manifest.Redistributables ?? []).Select(r => new NamedRef(r.Id, r.Name ?? "")).ToList(),
            InLibrary = inLibrary,
            ServerCreatedOn = manifest.CreatedOn == default ? null : manifest.CreatedOn,
            ServerUpdatedOn = manifest.UpdatedOn == default ? null : manifest.UpdatedOn,
            ImportedOn = now,
        };
    }

    /// <summary>
    /// Makes the player's library on the active server exactly <paramref name="serverGameIds"/>. An empty list is
    /// ignored: the server answers that both for an empty library and when it fails.
    /// </summary>
    public async Task<(int Added, int Removed)> ReconcileLibraryAsync(IReadOnlyCollection<Guid> serverGameIds, CancellationToken cancellationToken = default)
    {
        if (serverGameIds.Count == 0)
            return (0, 0);

        var key = ServerKey;
        var wanted = serverGameIds.ToHashSet();

        await using var context = await OpenAsync(cancellationToken);

        var entries = await context.ServerCatalogEntries.Where(e => e.ServerKey == key).ToListAsync(cancellationToken);
        int added = 0, removed = 0;

        foreach (var entry in entries)
        {
            var inLibrary = wanted.Contains(entry.ServerGameId);

            if (entry.InLibrary == inLibrary)
                continue;

            entry.InLibrary = inLibrary;

            if (inLibrary) added++; else removed++;
        }

        await context.SaveChangesAsync(cancellationToken);

        return (added, removed);
    }

    /// <summary>Adds to or removes from the player's library on the active server.</summary>
    public async Task SetInLibraryAsync(IEnumerable<Guid> serverGameIds, bool inLibrary, CancellationToken cancellationToken = default)
    {
        var ids = serverGameIds.ToHashSet();
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        foreach (var entry in await context.ServerCatalogEntries.Where(e => e.ServerKey == key && ids.Contains(e.ServerGameId)).ToListAsync(cancellationToken))
            entry.InLibrary = inLibrary;

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The server game ids in the player's library on the active server.</summary>
    public async Task<HashSet<Guid>> GetLibraryIdsAsync(CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        return (await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && e.InLibrary)
            .Select(e => e.ServerGameId)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    #endregion

    #region Play sessions

    public async Task<PlaySession?> GetLatestSessionAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, gameId, cancellationToken);

        var session = await context.LocalPlaySessions.AsNoTracking()
            .Where(s => s.GameRecordId == recordId && (s.UserId == userId || s.UserId == null))
            .OrderByDescending(s => s.EndedOn)
            .FirstOrDefaultAsync(cancellationToken);

        return session == null ? null : ToSession(session, gameId);
    }

    public async Task<List<PlaySession>> ListSessionsAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, gameId, cancellationToken);

        return (await context.LocalPlaySessions.AsNoTracking()
            .Where(s => s.GameRecordId == recordId)
            .ToListAsync(cancellationToken))
            .Select(s => ToSession(s, gameId))
            .ToList();
    }

    /// <summary>Starts a session, ending none: an open one left by a crash for the same player is dropped first.</summary>
    public async Task<Guid?> StartSessionAsync(Guid gameId, Guid userId, string? deviceId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, gameId, cancellationToken);

        if (!await context.GameRecords.AnyAsync(r => r.Id == recordId, cancellationToken))
            return null;

        var open = await context.LocalPlaySessions
            .Where(s => s.GameRecordId == recordId && s.UserId == userId && s.EndedOn == null)
            .ToListAsync(cancellationToken);

        context.LocalPlaySessions.RemoveRange(open);

        var session = new LocalPlaySession
        {
            GameRecordId = recordId,
            StartedOn = DateTime.UtcNow,
            DeviceId = deviceId,
            UserId = userId,
        };

        context.LocalPlaySessions.Add(session);

        await context.SaveChangesAsync(cancellationToken);

        return session.Id;
    }

    /// <summary>Ends the player's open session of the game and adds it to the record's playtime.</summary>
    public async Task EndSessionAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, gameId, cancellationToken);

        var open = await context.LocalPlaySessions
            .Where(s => s.GameRecordId == recordId && s.UserId == userId && s.EndedOn == null)
            .OrderByDescending(s => s.StartedOn)
            .FirstOrDefaultAsync(cancellationToken);

        if (open == null)
            return;

        await records.EndLocalPlaySessionAsync(open.Id, DateTime.UtcNow, cancellationToken);
    }

    /// <summary>Adds the server's sessions of its game that aren't here yet, and recomputes playtime.</summary>
    public async Task<int> ImportServerSessionsAsync(Guid serverGameId, IEnumerable<SDK.Models.PlaySession> sessions, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, serverGameId, cancellationToken);
        var record = await context.GameRecords.FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        if (record == null)
            return 0;

        var known = (await context.LocalPlaySessions
            .Where(s => s.ServerSessionId != null)
            .Select(s => s.ServerSessionId!.Value)
            .ToListAsync(cancellationToken)).ToHashSet();

        var added = 0;

        foreach (var remote in sessions)
        {
            if (remote.Start == null || !known.Add(remote.Id))
                continue;

            context.LocalPlaySessions.Add(new LocalPlaySession
            {
                GameRecordId = recordId,
                StartedOn = ServerCatalogWriterTime(remote.Start.Value),
                EndedOn = remote.End is { } end ? ServerCatalogWriterTime(end) : null,
                UserId = remote.UserId,
                ServerSessionId = remote.Id,
            });

            added++;
        }

        if (added > 0)
        {
            await ServerCatalogWriter.RecomputeProgressionAsync(context, record, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }

        return added;
    }

    private static DateTime ServerCatalogWriterTime(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

    private static PlaySession ToSession(LocalPlaySession session, Guid gameId) => new()
    {
        Id = session.ServerSessionId ?? session.Id,
        GameId = gameId,
        UserId = session.UserId ?? Guid.Empty,
        Start = session.StartedOn,
        End = session.EndedOn,
        CreatedOn = session.StartedOn,
        UpdatedOn = session.EndedOn ?? session.StartedOn,
    };

    #endregion

    #region Media

    public async Task<Media?> GetMediaAsync(Guid mediaId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var row = await context.GameArtwork.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ServerMediaId == mediaId || a.Id == mediaId, cancellationToken);

        if (row == null)
            return null;

        var key = ServerKey;
        var gameId = await context.ServerCatalogEntries
            .Where(e => e.ServerKey == key && e.GameRecordId == row.GameRecordId)
            .Select(e => (Guid?)e.ServerGameId)
            .FirstOrDefaultAsync(cancellationToken) ?? row.GameRecordId;

        return ToMedia(row, gameId);
    }

    public async Task<List<Media>> ListMediaAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var recordId = await RecordIdOfAsync(context, gameId, cancellationToken);

        return (await context.GameArtwork.AsNoTracking()
            .Where(a => a.GameRecordId == recordId)
            .OrderBy(a => a.SortOrder)
            .ToListAsync(cancellationToken))
            .Select(a => ToMedia(a, gameId))
            .ToList();
    }

    #endregion

    #region Tools

    public async Task<Tool?> GetToolAsync(Guid toolId, CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        var tool = await context.ServerTools.AsNoTracking().FirstOrDefaultAsync(t => t.ServerKey == key && t.ToolId == toolId, cancellationToken);

        return tool == null ? null : ToTool(tool);
    }

    /// <summary>Writes a server's tool from its manifest.</summary>
    public async Task ImportToolAsync(SDK.Models.Manifest.Tool manifest, CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        var tool = await context.ServerTools.FirstOrDefaultAsync(t => t.ServerKey == key && t.ToolId == manifest.Id, cancellationToken);

        if (tool == null)
        {
            tool = new ServerTool { ServerKey = key, ToolId = manifest.Id };
            context.ServerTools.Add(tool);
        }

        tool.Name = manifest.Name ?? "";
        tool.Description = manifest.Description;
        tool.Notes = manifest.Notes;
        tool.ServerCreatedOn = manifest.CreatedOn == default ? null : manifest.CreatedOn;
        tool.ServerUpdatedOn = manifest.UpdatedOn == default ? null : manifest.UpdatedOn;
        tool.ImportedOn = DateTime.UtcNow;

        var gameIds = (manifest.Games ?? []).Select(g => g.Id).Where(id => id != Guid.Empty).Distinct().ToList();

        if (gameIds.Count > 0 || tool.GameIds.Count == 0)
            tool.GameIds = gameIds.Union(tool.GameIds).ToList();

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Adds the game to the tools the game's manifest lists (the server says which tools a game has).</summary>
    public async Task LinkToolsAsync(Guid serverGameId, IEnumerable<SDK.Models.Manifest.Tool> manifests, CancellationToken cancellationToken = default)
    {
        foreach (var manifest in manifests)
        {
            if (manifest.Games == null || manifest.Games.All(g => g.Id != serverGameId))
                (manifest.Games ??= new List<SDK.Models.Manifest.Game>()).Add(new SDK.Models.Manifest.Game { Id = serverGameId });

            await ImportToolAsync(manifest, cancellationToken);
        }
    }

    public async Task<List<GameTool>> ListToolInstallsAsync(Guid? gameId = null, Guid? toolId = null, bool installedOnly = true, CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        var query = context.GameToolInstalls.AsNoTracking().Where(i => i.ServerKey == key);

        if (gameId is Guid g)
            query = query.Where(i => i.ServerGameId == g);

        if (toolId is Guid t)
            query = query.Where(i => i.ToolId == t);

        if (installedOnly)
            query = query.Where(i => i.Installed);

        var installs = await query.ToListAsync(cancellationToken);
        var toolIds = installs.Select(i => i.ToolId).Distinct().ToList();
        var tools = await context.ServerTools.AsNoTracking().Where(x => x.ServerKey == key && toolIds.Contains(x.ToolId)).ToListAsync(cancellationToken);

        return installs.Select(i => new GameTool
        {
            GameId = i.ServerGameId,
            ToolId = i.ToolId,
            Installed = i.Installed,
            InstallDirectory = i.InstallDirectory,
            InstalledVersion = i.InstalledVersion,
            InstalledOn = i.InstalledOn,
            Tool = tools.FirstOrDefault(x => x.ToolId == i.ToolId) is { } tool ? ToTool(tool) : null!,
        }).ToList();
    }

    public async Task SetToolInstallAsync(Guid gameId, Guid toolId, bool installed, string? installDirectory, string? version, CancellationToken cancellationToken = default)
    {
        var key = ServerKey;

        await using var context = await OpenAsync(cancellationToken);

        var row = await context.GameToolInstalls.FirstOrDefaultAsync(i => i.ServerKey == key && i.ServerGameId == gameId && i.ToolId == toolId, cancellationToken);

        if (row == null)
        {
            if (!installed)
                return;

            row = new GameToolInstall { ServerKey = key, ServerGameId = gameId, ToolId = toolId };
            context.GameToolInstalls.Add(row);
        }

        row.Installed = installed;
        row.InstallDirectory = installed ? installDirectory : null;
        row.InstalledVersion = installed ? version : null;
        row.InstalledOn = installed ? row.InstalledOn ?? DateTime.UtcNow : null;

        await context.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Users

    public async Task<User?> GetUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var row = await context.KeyValues.AsNoTracking().FirstOrDefaultAsync(k => k.Key == ServerUsers.Key(ServerKey, userId), cancellationToken);
        var user = ServerUsers.Parse(row?.Value);

        if (user == null)
            return null;

        return new User
        {
            Id = userId,
            UserName = user.UserName,
            Alias = user.Alias,
            Avatar = user.AvatarFileId is Guid fileId
                ? new Media { Id = fileId, FileId = fileId, Crc32 = user.AvatarCrc32 ?? "", Type = MediaType.Avatar, UserId = userId }
                : null,
        };
    }

    public async Task SaveUserAsync(User user, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var key = ServerUsers.Key(ServerKey, user.Id);
        var row = await context.KeyValues.FirstOrDefaultAsync(k => k.Key == key, cancellationToken);

        if (row == null)
        {
            row = new KeyValueEntry { Key = key };
            context.KeyValues.Add(row);
        }

        row.Value = ServerUsers.Serialize(new ServerUser(user.Id, user.UserName, user.Alias, user.Avatar?.FileId, user.Avatar?.Crc32));
        row.UpdatedOn = DateTime.UtcNow.ToString("O");

        await context.SaveChangesAsync(cancellationToken);
    }

    #endregion
}
