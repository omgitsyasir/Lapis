using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Records;

/// <summary>What a server says about one of its games, as written into records.db.</summary>
public sealed record ServerGameDocument
{
    public required string ServerKey { get; init; }
    public required Guid ServerGameId { get; init; }
    public required string Title { get; init; }
    public string? SortTitle { get; init; }
    public string? Description { get; init; }
    public string? Notes { get; init; }
    public DateTime? ReleasedOn { get; init; }
    public bool Singleplayer { get; init; }

    /// <summary>The SDK's <c>GameType</c> name.</summary>
    public string GameType { get; init; } = "MainGame";

    /// <summary>The SDK's <c>GameInstallLocation</c> name.</summary>
    public string InstallTo { get; init; } = "OwnDirectory";

    public bool ShowInLibrary { get; init; } = true;
    public Guid? BaseGameId { get; init; }
    public string? LatestVersion { get; init; }
    public Guid? LatestVersionId { get; init; }
    public string? OptionSchema { get; init; }
    public IReadOnlyList<ExternalIdEntry> ExternalIds { get; init; } = [];
    public IReadOnlyList<MultiplayerModeProfile> Modes { get; init; } = [];
    public GameTaxonomy Taxonomy { get; init; } = new();
    public string? Engine { get; init; }
    public IReadOnlyList<NamedRef> Redistributables { get; init; } = [];

    /// <summary>Whether the player's library holds it; null leaves it as stored.</summary>
    public bool? InLibrary { get; init; }

    public DateTime? ServerCreatedOn { get; init; }
    public DateTime? ServerUpdatedOn { get; init; }
    public DateTime ImportedOn { get; init; }

    /// <summary>
    /// Main games, and games installed to their own folder that show in the library, are library games; the rest
    /// (addons into a base game's folder) are kept but hidden.
    /// </summary>
    public bool IsLibraryGame => GameType == "MainGame" || (InstallTo == "OwnDirectory" && ShowInLibrary);
}

/// <param name="Id">The server's media id.</param>
/// <param name="MediaType">The SDK's <c>MediaType</c> name.</param>
public sealed record ServerMediaDocument(
    Guid Id,
    Guid FileId,
    string MediaType,
    string? Name,
    string? SourceUrl,
    string? MimeType,
    string? Crc32,
    int SortOrder,
    DateTime CreatedOn,
    DateTime UpdatedOn,
    string? LocalPath = null);

/// <summary>A game's install, as written into records.db.</summary>
public sealed record InstallDocument(
    bool Installed,
    string? InstallDirectory,
    string? InstalledVersion,
    Guid? InstalledVersionId,
    DateTime? InstalledOn,
    bool AutoUpdate = true,
    string? Options = null,
    string? RedistributableOptions = null);

/// <summary>
/// Puts a server's games into records.db by <see cref="RecordReconciler"/>'s rules: the live library sync and
/// the one-time <c>LANCommander.db</c> import both write through here, so a game reads the same however it
/// arrived. Each method works on a tracked record in the caller's context; the caller saves.
/// </summary>
public static class ServerCatalogWriter
{
    public const string Source = SourceProviders.LapisServer;

    /// <summary>The record for the server's game, found by binding or store id, else made.</summary>
    public static Task<ResolvedRecord> ResolveAsync(LapisRecordsContext context, ServerGameDocument game, DateTime now, ILogger? logger = null, CancellationToken cancellationToken = default)
        => RecordReconciler.ResolveAsync(
            context,
            new BindingKey(SourceProviders.LapisServer, NormalizeServerKey(game.ServerKey), game.ServerGameId.ToString("D")),
            game.Title,
            game.SortTitle,
            game.IsLibraryGame ? StoreIdentity(game.ExternalIds) : null,
            now,
            logger,
            cancellationToken);

    /// <summary>A server address as a binding scope: scheme, host and port, lowercase.</summary>
    public static string ServerKey(Uri? serverAddress)
        => serverAddress == null ? "" : serverAddress.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    public static string NormalizeServerKey(string? key) => (key ?? "").Trim().TrimEnd('/').ToLowerInvariant();

    /// <summary>Steam, else GOG, from a server's external ids.</summary>
    public static GameIdentity? StoreIdentity(IEnumerable<ExternalIdEntry> externalIds)
    {
        string? Find(string provider) => externalIds
            .Where(e => string.Equals(e.Provider?.Trim(), provider, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.ExternalId?.Trim())
            .FirstOrDefault(id => !string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit));

        if (Find(GameIdentity.Steam) is { } steam)
            return GameIdentity.ForSteam(steam);

        if (Find(GameIdentity.Gog) is { } gog)
            return GameIdentity.ForGog(gog);

        return null;
    }

    /// <summary>Writes the server's view of the game: titles, visibility, multiplayer, metadata and its catalog entry.</summary>
    public static async Task ApplyGameAsync(LapisRecordsContext context, ResolvedRecord resolved, ServerGameDocument game, DateTime now, CancellationToken cancellationToken = default)
    {
        var record = resolved.Record;
        var serverKey = NormalizeServerKey(game.ServerKey);

        RecordReconciler.SetIfChanged(record.Title, game.Title ?? "", v => record.Title = v);
        RecordReconciler.SetIfChanged(record.SortTitle, string.IsNullOrWhiteSpace(game.SortTitle) ? null : game.SortTitle, v => record.SortTitle = v);
        RecordReconciler.SetIfChanged(record.Hidden, !game.IsLibraryGame, v => record.Hidden = v);
        RecordReconciler.TouchBinding(resolved.Binding, game.Title, now);

        var multiplayer = new MultiplayerProfile
        {
            Singleplayer = game.Singleplayer,
            Modes = game.Modes
                .OrderBy(m => m.Type, StringComparer.Ordinal)
                .ThenBy(m => m.Protocol, StringComparer.Ordinal)
                .ThenBy(m => m.MinPlayers).ThenBy(m => m.MaxPlayers).ThenBy(m => m.Spectators)
                .ThenBy(m => m.Description, StringComparer.Ordinal)
                .ToList(),
        };

        RecordReconciler.SetIfChanged(record.MultiplayerProfile, multiplayer, v => record.MultiplayerProfile = v);

        var metadata = record.Metadata ??= await context.GameMetadata.FirstOrDefaultAsync(m => m.GameRecordId == record.Id, cancellationToken)
                                         ?? NewMetadata(record, now);

        // The server's fields are its own; a store's extras (protection, store URL) stay
        SetMetadata(metadata, m => m.Description, game.Description, now);
        SetMetadata(metadata, m => m.Notes, game.Notes, now);
        SetMetadata(metadata, m => m.ReleasedOn, game.ReleasedOn, now);
        SetMetadata(metadata, m => m.Engine, game.Engine, now);
        SetMetadata(metadata, m => m.Taxonomy, game.Taxonomy, now);

        if (metadata.Source == null || metadata.Source == Source)
            SetMetadata(metadata, m => m.Source, Source, now);

        var entry = record.ServerEntries.FirstOrDefault(e => e.ServerKey == serverKey && e.ServerGameId == game.ServerGameId)
                    ?? await context.ServerCatalogEntries.FirstOrDefaultAsync(e => e.ServerKey == serverKey && e.ServerGameId == game.ServerGameId, cancellationToken);

        if (entry == null)
        {
            entry = new ServerCatalogEntry { ServerKey = serverKey, ServerGameId = game.ServerGameId };
            record.ServerEntries.Add(entry);
        }
        else if (entry.GameRecordId != record.Id && entry.GameRecordId != Guid.Empty)
        {
            // The binding moved to another record: the entry goes with it
            entry.GameRecordId = record.Id;
        }

        RecordReconciler.SetIfChanged(entry.GameType, game.GameType, v => entry.GameType = v);
        RecordReconciler.SetIfChanged(entry.InstallTo, game.InstallTo, v => entry.InstallTo = v);
        RecordReconciler.SetIfChanged(entry.ShowInLibrary, game.ShowInLibrary, v => entry.ShowInLibrary = v);
        RecordReconciler.SetIfChanged(entry.BaseGameId, game.BaseGameId is { } b && b != Guid.Empty ? b : null, v => entry.BaseGameId = v);
        RecordReconciler.SetIfChanged(entry.LatestVersion, game.LatestVersion, v => entry.LatestVersion = v);
        RecordReconciler.SetIfChanged(entry.LatestVersionId, game.LatestVersionId, v => entry.LatestVersionId = v);
        RecordReconciler.SetIfChanged(entry.OptionSchema, game.OptionSchema, v => entry.OptionSchema = v);
        RecordReconciler.SetIfChanged(entry.ServerCreatedOn, game.ServerCreatedOn, v => entry.ServerCreatedOn = v);
        RecordReconciler.SetIfChanged(entry.ServerUpdatedOn, game.ServerUpdatedOn, v => entry.ServerUpdatedOn = v);
        RecordReconciler.SetIfChanged(entry.ImportedOn, game.ImportedOn == default ? now : game.ImportedOn, v => entry.ImportedOn = v);

        if (!entry.ExternalIds.SequenceEqual(game.ExternalIds))
            entry.ExternalIds = game.ExternalIds.ToList();

        if (!entry.Redistributables.SequenceEqual(game.Redistributables))
            entry.Redistributables = game.Redistributables.ToList();

        if (game.InLibrary is bool inLibrary)
            RecordReconciler.SetIfChanged(entry.InLibrary, inLibrary, v => entry.InLibrary = v);
    }

    /// <summary>Makes the record's server artwork exactly <paramref name="media"/>, matched by the server's media id.</summary>
    public static async Task ApplyMediaAsync(LapisRecordsContext context, GameRecord record, IReadOnlyList<ServerMediaDocument> media, DateTime now, CancellationToken cancellationToken = default)
    {
        var existing = record.Artwork.Count > 0
            ? record.Artwork.ToList()
            : await context.GameArtwork.Where(a => a.GameRecordId == record.Id).ToListAsync(cancellationToken);

        var serverArt = existing.Where(a => a.Source == Source && a.ServerMediaId != null).ToList();
        var wanted = media.Select(m => m.Id).ToHashSet();

        foreach (var stale in serverArt.Where(a => !wanted.Contains(a.ServerMediaId!.Value)))
        {
            context.GameArtwork.Remove(stale);
            record.Artwork.Remove(stale);
        }

        foreach (var item in media)
        {
            var row = serverArt.FirstOrDefault(a => a.ServerMediaId == item.Id);

            if (row == null)
            {
                row = new GameArtwork { ServerMediaId = item.Id, Source = Source, CreatedOn = now };
                record.Artwork.Add(row);
            }

            ApplyMedia(row, item, now);
        }
    }

    public static void ApplyMedia(GameArtwork row, ServerMediaDocument item, DateTime now)
    {
        var kind = KindOf(item.MediaType);
        var changed = row.Kind != kind || row.MediaType != item.MediaType || row.FileId != item.FileId || row.Crc32 != item.Crc32
                      || row.Name != item.Name || row.RemoteUrl != item.SourceUrl || row.MimeType != item.MimeType
                      || row.SortOrder != item.SortOrder || (item.LocalPath != null && row.LocalPath != item.LocalPath);

        if (!changed)
            return;

        // A new file (id or checksum) lands at a new cached path; an old local path no longer applies
        if (row.FileId != item.FileId || row.Crc32 != item.Crc32)
            row.LocalPath = null;

        row.Kind = kind;
        row.MediaType = item.MediaType;
        row.FileId = item.FileId;
        row.Crc32 = item.Crc32;
        row.Name = item.Name;
        row.RemoteUrl = item.SourceUrl;
        row.MimeType = item.MimeType;
        row.SortOrder = item.SortOrder;
        row.LocalPath = item.LocalPath ?? row.LocalPath;
        row.UpdatedOn = now;
    }

    /// <summary>
    /// Writes the install: its row, and the base layer when the game has a folder of its own (an addon in its
    /// base game's folder keeps the folder on its installation row only). A base layer is removed on uninstall
    /// only if it's still at the folder this install put there.
    /// </summary>
    public static async Task ApplyInstallAsync(LapisRecordsContext context, GameRecord record, InstallDocument install, bool ownFolder, DateTime now, CancellationToken cancellationToken = default)
    {
        var row = record.Installation ??= await context.GameInstallations.FirstOrDefaultAsync(i => i.GameRecordId == record.Id, cancellationToken)
                                         ?? new GameInstallation { GameRecordId = record.Id, UpdatedOn = now };

        if (context.Entry(row).State == EntityState.Detached)
            record.Installation = row;

        var previousFolder = row.InstallDirectory;
        var folder = install.Installed && !string.IsNullOrWhiteSpace(install.InstallDirectory) ? install.InstallDirectory : null;
        var state = folder != null ? "Installed" : (row.State is "Installed" or "Staged" or "Broken" ? "Available" : row.State);

        var changed = false;
        void Set<T>(T current, T value, Action<T> set) { if (!EqualityComparer<T>.Default.Equals(current, value)) { set(value); changed = true; } }

        Set(row.State, state, v => row.State = v);
        Set(row.InstallDirectory, folder, v => row.InstallDirectory = v);
        Set(row.InstalledVersion, folder != null ? install.InstalledVersion : null, v => row.InstalledVersion = v);
        Set(row.InstalledVersionId, folder != null ? install.InstalledVersionId : null, v => row.InstalledVersionId = v);
        Set(row.InstalledOn, folder != null ? AsUtc(install.InstalledOn) : null, v => row.InstalledOn = v);
        Set(row.AutoUpdate, install.AutoUpdate, v => row.AutoUpdate = v);
        Set(row.Options, install.Options, v => row.Options = v);
        Set(row.RedistributableOptions, install.RedistributableOptions, v => row.RedistributableOptions = v);

        if (folder != null && row.StateDetail != null)
            Set(row.StateDetail, (string?)null, v => row.StateDetail = v);

        if (changed)
            row.UpdatedOn = now;

        if (ownFolder)
            RecordReconciler.ApplyBaseLayer(context, record, folder, folder != null ? install.InstalledVersion : null, previousFolder, now);
    }

    /// <summary>Recomputes the record's playtime from its ended sessions.</summary>
    public static async Task RecomputeProgressionAsync(LapisRecordsContext context, GameRecord record, CancellationToken cancellationToken = default)
    {
        var sessions = await context.LocalPlaySessions
            .Where(s => s.GameRecordId == record.Id)
            .Select(s => new { s.StartedOn, s.EndedOn })
            .ToListAsync(cancellationToken);

        // Tracked sessions not saved yet count too
        var pending = context.ChangeTracker.Entries<LocalPlaySession>()
            .Where(e => e.State == EntityState.Added && e.Entity.GameRecordId == record.Id)
            .Select(e => new { e.Entity.StartedOn, e.Entity.EndedOn });

        var progression = Progression.From(sessions.Concat(pending).Select(s => (s.StartedOn, s.EndedOn)));

        if (progression != null)
            RecordReconciler.SetIfChanged(record.ProgressionState, progression, v => record.ProgressionState = v);
    }

    /// <summary>The artwork kind for an SDK media type name.</summary>
    public static string KindOf(string? mediaType) => mediaType switch
    {
        "Cover" => "Poster",
        "Background" => "Hero",
        "Logo" => "Logo",
        "Icon" => "Icon",
        "Grid" => "Header",
        "Screenshot" => "Screenshot",
        "Video" => "Video",
        _ => "Other",
    };

    private static GameMetadataEntry NewMetadata(GameRecord record, DateTime now)
    {
        var metadata = new GameMetadataEntry { GameRecordId = record.Id, UpdatedOn = now };
        record.Metadata = metadata;
        return metadata;
    }

    private static void SetMetadata<T>(GameMetadataEntry metadata, System.Linq.Expressions.Expression<Func<GameMetadataEntry, T>> property, T value, DateTime now)
    {
        var member = (System.Reflection.PropertyInfo)((System.Linq.Expressions.MemberExpression)property.Body).Member;
        var current = (T?)member.GetValue(metadata);

        if (EqualityComparer<T>.Default.Equals(current!, value))
            return;

        member.SetValue(metadata, value);
        metadata.UpdatedOn = now;
    }

    internal static DateTime? AsUtc(DateTime? value)
        => value is not { } v ? null : v.Kind switch
        {
            DateTimeKind.Utc => v,
            DateTimeKind.Local => v.ToUniversalTime(),
            _ => DateTime.SpecifyKind(v, DateTimeKind.Utc),
        };
}

/// <summary>Playtime from sessions: the sum of ended ones, first and last played.</summary>
public static class Progression
{
    public static ProgressionState? From(IEnumerable<(DateTime Start, DateTime? End)> sessions)
    {
        var list = sessions.Select(s => (Start: ServerCatalogWriter.AsUtc(s.Start)!.Value, End: ServerCatalogWriter.AsUtc(s.End))).ToList();

        if (list.Count == 0)
            return null;

        var seconds = list.Where(s => s.End > s.Start).Sum(s => (long)(s.End!.Value - s.Start).TotalSeconds);

        return new ProgressionState
        {
            FirstPlayedOn = list.Min(s => s.Start),
            LastPlayedOn = list.Max(s => s.End ?? s.Start),
            PlaytimeSeconds = seconds,
            SessionCount = list.Count,
        };
    }
}
