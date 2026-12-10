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

/// <summary>
/// Brings the upstream <c>LANCommander.db</c>'s games into <c>records.db</c>, idempotently: each game is found
/// again by its <see cref="SourceBinding"/> (<see cref="SourceProviders.LapisServer"/>, the server's key, the
/// game's id), never by title. Runs at startup and after installs; reads <c>LANCommander.db</c>, never writes it.
/// Identity, binding and base layer rules are <see cref="RecordReconciler"/>'s, shared with every library provider.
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
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>A server address as a binding scope: scheme, host and port, lowercase.</summary>
    public static string ServerKey(Uri? serverAddress)
        => serverAddress == null ? "" : serverAddress.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    /// <summary>Adopts every eligible game; one run at a time.</summary>
    public async Task<LibrarySyncResult> AdoptAsync(DatabaseContext legacy, string serverKey, CancellationToken cancellationToken = default)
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

    private async Task<LibrarySyncResult> AdoptCoreAsync(DatabaseContext legacy, string serverKey, CancellationToken cancellationToken)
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
            .ToDictionary(g => g.Key, g => g.Select(s => (s.Start, s.End)).ToList());

        int created = 0, linked = 0, updated = 0, unchanged = 0, failed = 0;

        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                switch (await AdoptOneAsync(game, serverKey, sessions.GetValueOrDefault(game.Id), cancellationToken))
                {
                    case RecordOutcome.Created: created++; break;
                    case RecordOutcome.Linked: linked++; break;
                    case RecordOutcome.Updated: updated++; break;
                    default: unchanged++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _logger.LogWarning(ex, "[Records] Couldn't adopt {Title} ({GameId})", game.Title, game.Id);
            }
        }

        var result = new LibrarySyncResult(games.Count, created, linked, updated, unchanged, failed);

        _logger.LogInformation("[Records] Adopted LANCommander.db games for {Server}: {Result}", serverKey, result);

        return result;
    }

    private async Task<RecordOutcome> AdoptOneAsync(LegacyGame game, string serverKey, List<(DateTime Start, DateTime? End)>? legacySessions, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var key = new BindingKey(SourceProviders.LapisServer, serverKey, game.Id.ToString("D"));
        var resolved = await RecordReconciler.ResolveAsync(context, key, game.Title, game.SortTitle, DeriveIdentity(game), now, _logger, cancellationToken);
        var record = resolved.Record;
        var previous = record.LegacyImportProfile;

        // Play time is upstream's sessions plus the ones Lapis ran itself, the same sum ending a local session adds to
        var localSessions = resolved.Outcome == RecordOutcome.Created
            ? []
            : await context.LocalPlaySessions
                .Where(s => s.GameRecordId == record.Id && s.EndedOn != null)
                .Select(s => new { s.StartedOn, s.EndedOn })
                .ToListAsync(cancellationToken);

        var progression = BuildProgression((legacySessions ?? []).Concat(localSessions.Select(s => (s.StartedOn, s.EndedOn))));

        Apply(record, resolved.Binding, game, progression, now);
        RecordReconciler.ApplyBaseLayer(context, record,
            game.Installed && !string.IsNullOrWhiteSpace(game.InstallDirectory) ? game.InstallDirectory : null,
            game.InstalledVersion, previous?.InstallDirectory, now);
        await ApplyManifestSavePathsAsync(context, record, game, cancellationToken);

        return await RecordReconciler.SaveAsync(context, resolved, now, cancellationToken);
    }

    private static void Apply(GameRecord record, SourceBinding binding, LegacyGame game, ProgressionState? progression, DateTime now)
    {
        SetIfChanged(record.Title, game.Title ?? "", v => record.Title = v);
        SetIfChanged(record.SortTitle, game.SortTitle, v => record.SortTitle = v);
        RecordReconciler.TouchBinding(binding, game.Title, now);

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

        RecordReconciler.ReplaceSource(context, record.SavePaths, desired, PathSources.Manifest);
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

    private static void SetIfChanged<T>(T current, T value, Action<T> set) => RecordReconciler.SetIfChanged(current, value, set);
}
