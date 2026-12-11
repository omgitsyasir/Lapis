using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using CoreMode = Lapis.Launcher.Core.Catalog.MultiplayerMode;

namespace Lapis.Launcher.Records;

/// <summary>
/// <see cref="ICatalogService"/> over records.db: every library game is a record, read as a
/// <see cref="GameEntity"/> the same way whatever its sources. Also keeps games' metadata and artwork
/// (<see cref="IGameMetadataStore"/>), so a page opens complete offline.
/// </summary>
public sealed class RecordCatalogService(
    IDbContextFactory<LapisRecordsContext> contexts,
    ICapabilityContextSource? capabilityContext = null,
    ILogger<RecordCatalogService>? logger = null) : ICatalogService, IGameMetadataStore
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public event EventHandler? Changed;

    /// <summary>Tells listeners records changed (a sync, an install, cached metadata).</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public async Task<IReadOnlyList<GameEntity>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var records = await GameRecordStore.WithChildren(context.GameRecords).AsNoTracking().AsSplitQuery()
            .Where(r => !r.Hidden)
            .ToListAsync(cancellationToken);

        return records.Select(RecordMapping.ToEntity)
            .OrderBy(e => e.DisplaySortTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<GameEntity?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var record = await GameRecordStore.WithChildren(context.GameRecords).AsNoTracking().AsSplitQuery()
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        return record == null ? null : RecordMapping.ToEntity(record);
    }

    public async Task<GameEntity?> ResolveAsync(CatalogKey key, CancellationToken cancellationToken = default)
    {
        if (key.IsEmpty)
            return null;

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var id = await RecordReconciler.FindHolderAsync(context, key.ToString(), cancellationToken);

        return id == null ? null : await GetAsync(id.Value, cancellationToken);
    }

    public async Task<GameEntity?> FindBySourceAsync(string driverKey, string scope, string externalKey, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var id = await context.SourceBindings
            .Where(b => b.Provider == driverKey && b.Scope == scope && b.ExternalKey == externalKey)
            .Select(b => (Guid?)b.GameRecordId)
            .FirstOrDefaultAsync(cancellationToken);

        return id == null ? null : await GetAsync(id.Value, cancellationToken);
    }

    public GameCapabilities CapabilitiesOf(GameEntity game)
        => GameCapabilities.For(game, capabilityContext?.Current ?? CapabilityContext.Offline);

    public async Task<bool> SaveAsync(Guid recordId, GameMetadata metadata, IReadOnlyList<ArtworkImage> artwork, bool replace = false, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var record = await context.GameRecords
            .Include(r => r.Metadata)
            .Include(r => r.Artwork)
            .FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        if (record == null)
            return false;

        var now = DateTime.UtcNow;
        var existing = record.Metadata == null ? GameMetadata.Empty : RecordMapping.ToMetadata(record.Metadata, record.MultiplayerProfile);
        var merged = replace ? metadata : existing.FillFrom(metadata);

        if (record.Metadata == null)
            record.Metadata = new GameMetadataEntry { GameRecordId = record.Id, UpdatedOn = now };

        RecordMapping.Apply(record.Metadata, merged, now);

        foreach (var image in artwork)
            RecordMapping.MergeArtwork(record, image, merged.Source ?? "manual", now);

        if (!context.ChangeTracker.HasChanges())
            return true;

        record.UpdatedOn = now;
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogDebug("[Records] Cached metadata and {Count} picture(s) for {Title}", artwork.Count, record.Title);
        NotifyChanged();

        return true;
    }

    public async Task<GameMetadata?> GetMetadataAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var record = await context.GameRecords.AsNoTracking().Include(r => r.Metadata).FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        return record?.Metadata == null ? null : RecordMapping.ToMetadata(record.Metadata, record.MultiplayerProfile);
    }

    public async Task<ArtworkSet> GetArtworkAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var artwork = await context.GameArtwork.AsNoTracking().Where(a => a.GameRecordId == recordId).ToListAsync(cancellationToken);

        return RecordMapping.ToArtwork(artwork);
    }
}

/// <summary>Records ↔ Core shapes.</summary>
public static class RecordMapping
{
    public static GameEntity ToEntity(GameRecord record)
    {
        CatalogKey.TryParse(record.CanonicalId, out var key);

        var install = InstallOf(record);

        return new GameEntity
        {
            Id = record.Id,
            CatalogKey = key,
            Title = record.Title,
            SortTitle = record.SortTitle,
            HasRecord = true,
            Hidden = record.Hidden,
            State = StateOf(record),
            StateDetail = record.Installation?.StateDetail,
            Sources = record.SourceBindings.Select(SourceOf).ToList(),
            Metadata = record.Metadata == null ? MetadataFromProfileOnly(record.MultiplayerProfile) : ToMetadata(record.Metadata, record.MultiplayerProfile),
            Artwork = ToArtwork(record.Artwork),
            Install = install,
            Play = record.ProgressionState is { } p
                ? new PlayStats(p.PlaytimeSeconds, p.LastPlayedOn, p.SessionCount, p.FirstPlayedOn)
                : PlayStats.None,
        };
    }

    /// <summary>The record's state: its installation's, else Installed when it has a base layer, else Available when a server offers it.</summary>
    public static GameState StateOf(GameRecord record)
    {
        if (record.Installation is { } installation && Enum.TryParse<GameState>(installation.State, out var state))
        {
            // An install row with no folder left behind and a base layer from another source: the layer wins
            if (state is GameState.Available or GameState.Catalog && record.BaseLayer?.RootPath is { Length: > 0 })
                return GameState.Installed;

            return state;
        }

        if (record.BaseLayer?.RootPath is { Length: > 0 })
            return GameState.Installed;

        return record.SourceBindings.Any(b => b.Provider == SourceProviders.LapisServer) ? GameState.Available : GameState.Catalog;
    }

    public static InstallInfo? InstallOf(GameRecord record)
    {
        var folder = record.Installation?.InstallDirectory ?? record.BaseLayer?.RootPath;

        if (string.IsNullOrWhiteSpace(folder))
            return null;

        return new InstallInfo(
            folder,
            record.Installation?.InstalledVersion ?? record.BaseLayer?.Version,
            record.Installation?.InstalledOn,
            record.BaseLayer?.TreeHash,
            record.Installation?.ExecutablePath);
    }

    public static GameSource SourceOf(SourceBinding binding)
    {
        var kind = binding.Provider switch
        {
            SourceProviders.LapisServer => GameSourceKind.Server,
            SourceProviders.Local => GameSourceKind.Local,
            SourceProviders.Steam or SourceProviders.Gog => GameSourceKind.Discover,
            "p2p" => GameSourceKind.Peer,
            _ => GameSourceKind.Depot,
        };

        return new GameSource(kind, binding.Provider, binding.Scope, binding.ExternalKey, binding.Title);
    }

    public static GameMetadata ToMetadata(GameMetadataEntry entry, MultiplayerProfile? multiplayer)
        => new()
        {
            Description = entry.Description,
            ShortDescription = entry.ShortDescription,
            Notes = entry.Notes,
            Developers = entry.Taxonomy.Developers,
            Publishers = entry.Taxonomy.Publishers,
            Genres = entry.Taxonomy.Genres,
            Tags = entry.Taxonomy.Tags,
            Platforms = entry.Taxonomy.Platforms,
            Collections = entry.Taxonomy.Collections,
            Categories = entry.Taxonomy.Categories,
            Engine = entry.Engine,
            ReleasedOn = entry.ReleasedOn,
            Singleplayer = multiplayer?.Singleplayer ?? false,
            MultiplayerModes = ModesOf(multiplayer),
            StoreUrl = entry.StoreUrl,
            Website = entry.Website,
            Protection = entry.Protection is { } p ? new ProtectionInfo(p.Drm, p.AntiCheat, p.Notice, p.RequiresThirdPartyAccount) : ProtectionInfo.None,
            Source = entry.Source,
            FetchedOn = entry.FetchedOn,
        };

    private static GameMetadata MetadataFromProfileOnly(MultiplayerProfile? multiplayer)
        => multiplayer == null ? GameMetadata.Empty : GameMetadata.Empty with { Singleplayer = multiplayer.Singleplayer, MultiplayerModes = ModesOf(multiplayer) };

    private static IReadOnlyList<CoreMode> ModesOf(MultiplayerProfile? multiplayer)
        => multiplayer?.Modes.Select(m => new CoreMode(m.Type, m.Protocol, m.MinPlayers, m.MaxPlayers, m.Spectators, m.Description)).ToList() ?? [];

    /// <summary>Writes <paramref name="metadata"/> into <paramref name="entry"/>, touching it only when something changed.</summary>
    public static void Apply(GameMetadataEntry entry, GameMetadata metadata, DateTime now)
    {
        var taxonomy = new GameTaxonomy
        {
            Developers = metadata.Developers.ToList(),
            Publishers = metadata.Publishers.ToList(),
            Genres = metadata.Genres.ToList(),
            Tags = metadata.Tags.ToList(),
            Platforms = metadata.Platforms.ToList(),
            Collections = metadata.Collections.ToList(),
            Categories = metadata.Categories.ToList(),
        };

        var protection = metadata.Protection.IsKnown
            ? new ProtectionProfile { Drm = metadata.Protection.Drm.ToList(), AntiCheat = metadata.Protection.AntiCheat.ToList(), Notice = metadata.Protection.Notice, RequiresThirdPartyAccount = metadata.Protection.RequiresThirdPartyAccount }
            : null;

        var changed = entry.Description != metadata.Description || entry.ShortDescription != metadata.ShortDescription
                      || entry.Notes != metadata.Notes || entry.Engine != metadata.Engine || entry.ReleasedOn != metadata.ReleasedOn
                      || entry.StoreUrl != metadata.StoreUrl || entry.Website != metadata.Website
                      || !Equals(entry.Taxonomy, taxonomy) || !Equals(entry.Protection, protection)
                      || entry.Source != metadata.Source || entry.FetchedOn != metadata.FetchedOn;

        if (!changed)
            return;

        entry.Description = metadata.Description;
        entry.ShortDescription = metadata.ShortDescription;
        entry.Notes = metadata.Notes;
        entry.Engine = metadata.Engine;
        entry.ReleasedOn = metadata.ReleasedOn;
        entry.StoreUrl = metadata.StoreUrl;
        entry.Website = metadata.Website;
        entry.Taxonomy = taxonomy;
        entry.Protection = protection;
        entry.Source = metadata.Source;
        entry.FetchedOn = metadata.FetchedOn;
        entry.UpdatedOn = now;
    }

    public static ArtworkSet ToArtwork(IEnumerable<GameArtwork> artwork)
        => new()
        {
            Images = artwork
                .Select(a => new ArtworkImage(Enum.TryParse<ArtworkKind>(a.Kind, out var kind) ? kind : ArtworkKind.Other, a.LocalPath, a.RemoteUrl, a.SortOrder))
                .ToList(),
        };

    /// <summary>
    /// Adds or updates the record's picture for <paramref name="image"/>: matched by kind and remote URL (or, for
    /// a single-picture kind, by kind and source), so caching the same picture twice keeps one row.
    /// </summary>
    public static void MergeArtwork(GameRecord record, ArtworkImage image, string source, DateTime now)
    {
        var kind = image.Kind.ToString();
        var single = image.Kind is ArtworkKind.Poster or ArtworkKind.Hero or ArtworkKind.Logo or ArtworkKind.Header or ArtworkKind.Icon;

        var row = record.Artwork.FirstOrDefault(a => a.Kind == kind && a.ServerMediaId == null
                                                    && ((image.RemoteUrl != null && a.RemoteUrl == image.RemoteUrl)
                                                        || (image.LocalPath != null && a.LocalPath == image.LocalPath)
                                                        || (single && a.Source == source)));

        if (row == null)
        {
            row = new GameArtwork
            {
                Kind = kind,
                MediaType = MediaTypeName(image.Kind),
                LocalPath = image.LocalPath,
                RemoteUrl = image.RemoteUrl,
                SortOrder = image.SortOrder,
                Source = source,
                CreatedOn = now,
                UpdatedOn = now,
            };

            SetCachedFile(row);
            record.Artwork.Add(row);

            return;
        }

        if (row.LocalPath == (image.LocalPath ?? row.LocalPath) && row.RemoteUrl == (image.RemoteUrl ?? row.RemoteUrl) && row.SortOrder == image.SortOrder)
            return;

        row.LocalPath = image.LocalPath ?? row.LocalPath;
        row.RemoteUrl = image.RemoteUrl ?? row.RemoteUrl;
        row.MediaType ??= MediaTypeName(image.Kind);
        row.SortOrder = image.SortOrder;
        row.UpdatedOn = now;
        SetCachedFile(row);
    }

    /// <summary>The SDK media type name for an artwork kind.</summary>
    public static string MediaTypeName(ArtworkKind kind) => kind switch
    {
        ArtworkKind.Poster => "Cover",
        ArtworkKind.Hero => "Background",
        ArtworkKind.Logo => "Logo",
        ArtworkKind.Icon => "Icon",
        ArtworkKind.Header => "Grid",
        ArtworkKind.Video => "Video",
        _ => "Screenshot",
    };

    /// <summary>
    /// A file cached in the media folder under the launcher's <c>{FileId}-{Crc32}</c> name gives the row those, so
    /// code that finds media by that name (the game page) finds it.
    /// </summary>
    private static void SetCachedFile(GameArtwork row)
    {
        var name = string.IsNullOrEmpty(row.LocalPath) ? null : Path.GetFileName(row.LocalPath);

        if (name is not { Length: > 37 } || name[36] != '-' || !Guid.TryParse(name.AsSpan(0, 36), out var fileId))
            return;

        var crc = name[37..];

        if (crc.Length is 0 or > 8)
            return;

        row.FileId = fileId;
        row.Crc32 = crc;
    }
}
