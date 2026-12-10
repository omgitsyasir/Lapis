using Lapis.Launcher.Data;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LegacyGame = Lapis.Launcher.Data.Models.Game;
using LegacyPlaySession = Lapis.Launcher.Data.Models.PlaySession;

namespace Lapis.Launcher.Records;

/// <param name="Seen">Games read from <c>LANCommander.db</c>.</param>
/// <param name="Created">New records.</param>
/// <param name="Linked">Games bound to a record that already existed (the same canonical id from another source).</param>
/// <param name="Updated">Records changed by a game already bound to them.</param>
/// <param name="Unchanged">Games whose records needed nothing.</param>
/// <param name="Failed">Games that couldn't be adopted (logged; the others still are).</param>
public sealed record LegacyAdoptionResult(int Seen, int Created, int Linked, int Updated, int Unchanged, int Failed);

/// <summary>
/// Brings the upstream <c>LANCommander.db</c>'s games into <c>records.db</c>, idempotently: each game is found
/// again by its <see cref="SourceBinding"/> (<see cref="SourceProviders.LapisServer"/>, the server's key, the
/// game's id), never by title. Runs at startup and after installs; reads <c>LANCommander.db</c>, never writes it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Main games and games installed to their own folder that show in the library are adopted; addons that
/// install into a base game's folder are left for overlay layers (Stage 3).</item>
/// <item>Canonical id: the game's Steam external id (<c>steam:{AppID}</c>), else GOG (<c>gog:{id}</c>), else
/// <c>local:{slug}</c> (<c>-2</c>, <c>-3</c>... when taken, games taken in ordinal title order, then id). A game whose store id is already a record's joins
/// that record, unless that record already has a game from the same server (two server games can't be one
/// record), in which case it gets a <c>local:</c> id. A record still on a <c>local:</c> id moves to the store
/// id once its game has one, keeping the old id as an alias.</item>
/// <item>The base layer follows the install (folder and version; either changing clears its tree hash); it's
/// removed on uninstall only if it's still the folder this adopter put there. Manifest save paths are replaced
/// as a set (<see cref="PathSources.Manifest"/>) while the game is installed and kept when it isn't.</item>
/// </list>
/// </remarks>
public sealed class LegacyGameAdopter(IDbContextFactory<LapisRecordsContext> contexts, ILogger<LegacyGameAdopter>? logger = null)
{
    /// <summary>How stale a binding's <see cref="SourceBinding.LastSeenOn"/> may get before a run refreshes it.</summary>
    internal static readonly TimeSpan LastSeenRefresh = TimeSpan.FromHours(24);

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>A server address as a binding scope: scheme, host and port, lowercase.</summary>
    public static string ServerKey(Uri? serverAddress)
        => serverAddress == null ? "" : serverAddress.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    /// <summary>Adopts every eligible game; one run at a time.</summary>
    public async Task<LegacyAdoptionResult> AdoptAsync(DatabaseContext legacy, string serverKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            return await AdoptCoreAsync(legacy, serverKey.Trim().TrimEnd('/').ToLowerInvariant(), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LegacyAdoptionResult> AdoptCoreAsync(DatabaseContext legacy, string serverKey, CancellationToken cancellationToken)
    {
        var games = await legacy.Set<LegacyGame>()
            .AsNoTracking()
            .Where(g => g.Type == GameType.MainGame || (g.InstallTo == GameInstallLocation.OwnDirectory && g.ShowInLibrary))
            .Include(g => g.ExternalIds)
            .Include(g => g.MultiplayerModes)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        // A fixed order, so games whose titles slug alike get the same -2, -3... on every machine and every run
        games = games.OrderBy(g => g.Title ?? "", StringComparer.Ordinal).ThenBy(g => g.Id).ToList();

        var sessions = (await legacy.Set<LegacyPlaySession>()
                .AsNoTracking()
                .Where(s => s.GameId != null && s.Start != null)
                .Select(s => new { GameId = s.GameId!.Value, Start = s.Start!.Value, s.End })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.GameId)
            .ToDictionary(g => g.Key, g => BuildProgression(g.Select(s => (s.Start, s.End))));

        int created = 0, linked = 0, updated = 0, unchanged = 0, failed = 0;

        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                switch (await AdoptOneAsync(game, serverKey, sessions.GetValueOrDefault(game.Id), cancellationToken))
                {
                    case Outcome.Created: created++; break;
                    case Outcome.Linked: linked++; break;
                    case Outcome.Updated: updated++; break;
                    default: unchanged++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _logger.LogWarning(ex, "[Records] Couldn't adopt {Title} ({GameId})", game.Title, game.Id);
            }
        }

        var result = new LegacyAdoptionResult(games.Count, created, linked, updated, unchanged, failed);

        _logger.LogInformation("[Records] Adopted LANCommander.db games for {Server}: {Result}", serverKey, result);

        return result;
    }

    private enum Outcome { Unchanged, Updated, Created, Linked }

    private async Task<Outcome> AdoptOneAsync(LegacyGame game, string serverKey, ProgressionState? progression, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var externalKey = game.Id.ToString("D");
        var outcome = Outcome.Unchanged;
        var desired = DeriveIdentity(game)?.ToString();

        var binding = await context.SourceBindings.FirstOrDefaultAsync(
            b => b.Provider == SourceProviders.LapisServer && b.Scope == serverKey && b.ExternalKey == externalKey, cancellationToken);

        var record = binding == null ? null : await LoadAsync(context, binding.GameRecordId, cancellationToken);

        if (record == null)
        {
            if (desired != null && await FindHolderAsync(context, desired, cancellationToken) is { } holder)
            {
                var sameSource = await context.SourceBindings.AnyAsync(
                    b => b.GameRecordId == holder && b.Provider == SourceProviders.LapisServer && b.Scope == serverKey, cancellationToken);

                if (sameSource)
                {
                    _logger.LogInformation("[Records] {Title} ({GameId}) has {CanonicalId}, which another game from this server already has; it gets a local id",
                        game.Title, game.Id, desired);
                    desired = null;
                }
                else
                {
                    record = await LoadAsync(context, holder, cancellationToken);
                    outcome = Outcome.Linked;
                }
            }

            if (record == null)
            {
                record = new GameRecord
                {
                    CanonicalId = desired ?? await UniqueLocalIdAsync(context, game.Title, cancellationToken),
                    Title = game.Title ?? "",
                    SortTitle = game.SortTitle,
                    CreatedOn = now,
                    UpdatedOn = now,
                };

                context.GameRecords.Add(record);
                outcome = Outcome.Created;
            }

            binding = new SourceBinding
            {
                Provider = SourceProviders.LapisServer,
                Scope = serverKey,
                ExternalKey = externalKey,
                Title = game.Title,
                FirstSeenOn = now,
                LastSeenOn = now,
            };

            record.SourceBindings.Add(binding);
        }
        else if (desired != null
                 && desired != record.CanonicalId
                 && record.CanonicalId.StartsWith(GameIdentity.Local + ":", StringComparison.Ordinal)
                 && await FindHolderAsync(context, desired, cancellationToken) == null)
        {
            _logger.LogInformation("[Records] {OldId} is now {NewId}", record.CanonicalId, desired);
            record.Aliases.Add(new GameIdentityAlias { CanonicalId = record.CanonicalId, RecordedOn = now });
            record.CanonicalId = desired;
        }

        var previous = record.LegacyImportProfile;

        Apply(record, binding!, game, progression, now);
        ApplyBaseLayer(context, record, game, previous, now);
        await ApplyManifestSavePathsAsync(context, record, game, cancellationToken);

        if (!context.ChangeTracker.HasChanges())
            return Outcome.Unchanged;

        record.UpdatedOn = now;
        await context.SaveChangesAsync(cancellationToken);

        return outcome == Outcome.Unchanged ? Outcome.Updated : outcome;
    }

    private static void Apply(GameRecord record, SourceBinding binding, LegacyGame game, ProgressionState? progression, DateTime now)
    {
        SetIfChanged(record.Title, game.Title ?? "", v => record.Title = v);
        SetIfChanged(record.SortTitle, game.SortTitle, v => record.SortTitle = v);
        SetIfChanged(binding.Title, game.Title, v => binding.Title = v);

        if (now - binding.LastSeenOn > LastSeenRefresh)
            binding.LastSeenOn = now;

        var multiplayer = new MultiplayerProfile
        {
            Singleplayer = game.Singleplayer,
            Modes = (game.MultiplayerModes ?? [])
                .Select(m => new MultiplayerModeProfile(m.Type.ToString(), m.NetworkProtocol.ToString(), m.MinPlayers, m.MaxPlayers, m.Spectators, m.Description))
                .OrderBy(m => m.Type, StringComparer.Ordinal)
                .ThenBy(m => m.Protocol, StringComparer.Ordinal)
                .ThenBy(m => m.MinPlayers).ThenBy(m => m.MaxPlayers).ThenBy(m => m.Spectators)
                .ThenBy(m => m.Description, StringComparer.Ordinal)
                .ToList(),
        };

        SetIfChanged(record.MultiplayerProfile, multiplayer, v => record.MultiplayerProfile = v);

        if (progression != null)
            SetIfChanged(record.ProgressionState, progression, v => record.ProgressionState = v);

        SetIfChanged(record.LegacyImportProfile, new LegacyImportProfile
        {
            LegacyGameId = game.Id,
            ServerKey = binding.Scope,
            GameType = game.Type.ToString(),
            Installed = game.Installed,
            InstallDirectory = game.InstallDirectory,
            InstalledVersion = game.InstalledVersion,
            InstalledVersionId = game.InstalledVersionId,
            InstalledOn = game.InstalledOn is { } on ? DateTime.SpecifyKind(on, on.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : on.Kind).ToUniversalTime() : null,
        }, v => record.LegacyImportProfile = v);
    }

    private static void ApplyBaseLayer(LapisRecordsContext context, GameRecord record, LegacyGame game, LegacyImportProfile? previous, DateTime now)
    {
        var baseLayer = record.BaseLayer;

        if (game.Installed && !string.IsNullOrWhiteSpace(game.InstallDirectory))
        {
            if (baseLayer == null)
            {
                record.Layers.Add(new GameLayer
                {
                    Kind = GameLayerKind.Base,
                    Name = "base",
                    Order = 0,
                    RootPath = game.InstallDirectory,
                    Version = game.InstalledVersion,
                    CreatedOn = now,
                    UpdatedOn = now,
                });

                return;
            }

            if (!string.Equals(baseLayer.RootPath, game.InstallDirectory, StringComparison.Ordinal)
                || !string.Equals(baseLayer.Version, game.InstalledVersion, StringComparison.Ordinal))
            {
                // Other files, or other versions of them: the old tree hash no longer says anything
                baseLayer.RootPath = game.InstallDirectory;
                baseLayer.Version = game.InstalledVersion;
                baseLayer.TreeHash = null;
                baseLayer.HashedOn = null;
                baseLayer.UpdatedOn = now;
            }
        }
        else if (baseLayer != null
                 && previous?.InstallDirectory is { } adoptedFrom
                 && string.Equals(baseLayer.RootPath, adoptedFrom, StringComparison.Ordinal))
        {
            context.GameLayers.Remove(baseLayer);
            record.Layers.Remove(baseLayer);
        }
    }

    private async Task ApplyManifestSavePathsAsync(LapisRecordsContext context, GameRecord record, LegacyGame game, CancellationToken cancellationToken)
    {
        if (!game.Installed || string.IsNullOrWhiteSpace(game.InstallDirectory))
            return;

        List<GameSavePath> desired;

        try
        {
            if (!ManifestHelper.Exists(game.InstallDirectory, game.Id))
                return;

            var manifest = await ManifestHelper.ReadAsync<SDK.Models.Manifest.Game>(game.InstallDirectory, game.Id);

            desired = (manifest?.SavePaths ?? [])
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "[Records] Couldn't read the manifest of {Title} in {Folder}", game.Title, game.InstallDirectory);
            return;
        }

        ReplaceSource(context, record.SavePaths, desired, PathSources.Manifest);
    }

    /// <summary>Makes <paramref name="source"/>'s entries in <paramref name="current"/> exactly <paramref name="desired"/>.</summary>
    internal static void ReplaceSource<T>(LapisRecordsContext context, ICollection<T> current, IReadOnlyCollection<T> desired, string source) where T : GamePathEntry
    {
        static string Key(GamePathEntry p) => string.Join('\u001f', p.Type, p.Path, p.WorkingDirectory, p.IsRegex, p.Platforms, p.Description);

        var existing = current.Where(p => p.Source == source).ToList();
        var wanted = desired.Select(Key).ToHashSet(StringComparer.Ordinal);
        var have = existing.Select(Key).ToHashSet(StringComparer.Ordinal);

        foreach (var stale in existing.Where(p => !wanted.Contains(Key(p))))
        {
            context.Remove(stale);
            current.Remove(stale);
        }

        foreach (var entry in desired.Where(p => have.Add(Key(p))))
            current.Add(entry);
    }

    private static GameIdentity? DeriveIdentity(LegacyGame game)
    {
        string? Find(string provider) => game.ExternalIds?
            .Where(e => string.Equals(e.Provider?.Trim(), provider, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.ExternalId?.Trim())
            .FirstOrDefault(id => !string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit));

        if (Find(GameIdentity.Steam) is { } steam)
            return GameIdentity.ForSteam(steam);

        if (Find(GameIdentity.Gog) is { } gog)
            return GameIdentity.ForGog(gog);

        return null;
    }

    internal static ProgressionState? BuildProgression(IEnumerable<(DateTime Start, DateTime? End)> sessions)
    {
        var list = sessions.Select(s => (Start: AsUtc(s.Start), End: s.End is { } end ? AsUtc(end) : (DateTime?)null)).ToList();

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

    private static DateTime AsUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

    private static Task<GameRecord> LoadAsync(LapisRecordsContext context, Guid id, CancellationToken cancellationToken)
        => GameRecordStore.WithChildren(context.GameRecords).AsSplitQuery().FirstAsync(r => r.Id == id, cancellationToken);

    /// <summary>The record that has <paramref name="canonicalId"/>, now or as an alias.</summary>
    private static async Task<Guid?> FindHolderAsync(LapisRecordsContext context, string canonicalId, CancellationToken cancellationToken)
        => await context.GameRecords.Where(r => r.CanonicalId == canonicalId).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken)
           ?? await context.GameIdentityAliases.Where(a => a.CanonicalId == canonicalId).Select(a => (Guid?)a.GameRecordId).FirstOrDefaultAsync(cancellationToken);

    private static async Task<string> UniqueLocalIdAsync(LapisRecordsContext context, string? title, CancellationToken cancellationToken)
    {
        var baseId = GameIdentity.ForLocal(title ?? "").ToString();
        var candidate = baseId;

        for (var n = 2; await FindHolderAsync(context, candidate, cancellationToken) != null; n++)
            candidate = $"{baseId}-{n}";

        return candidate;
    }

    private static void SetIfChanged<T>(T current, T value, Action<T> set)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
            set(value);
    }
}
