using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Saves;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Core.Launching;

public enum LaunchBlockKind
{
    NotFound,
    NotInstalled,
    FolderMissing,

    /// <summary>Staged: it needs the player first (Configure &amp; Play).</summary>
    NeedsSetup,

    NoExecutable,
    AlreadyRunning,
    VerificationFailed,
}

/// <summary>Why a game can't be started, in words for the player.</summary>
public sealed record LaunchBlock(LaunchBlockKind Kind, string Message, IReadOnlyList<string>? Details = null);

/// <summary>What the player asked for.</summary>
/// <param name="ActionName">The launch action's name, when the game has several (passed to the runner).</param>
/// <param name="ExecutablePath">A program to run instead of the game's primary one (relative to the folder, or absolute).</param>
/// <param name="ConfigureFirst">Configure &amp; Play: set a staged game up (apply its overlay when that's allowed) and play.</param>
/// <param name="ConfirmOverlay">The player confirmed an overlay that needs asking (<see cref="OverlaySafety.AskFirst"/>).</param>
/// <param name="PlayWithoutOverlay">Play a staged game as it is, with no overlay: the way to play a protected title.</param>
/// <param name="VerifyFirst">Verify the files before starting; a mismatch is a warning, or a block with <paramref name="RequireVerified"/>.</param>
public sealed record LaunchRequest(Guid RecordId)
{
    public string? ActionName { get; init; }
    public string? ExecutablePath { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public string? DeviceId { get; init; }
    public bool ConfigureFirst { get; init; }
    public bool ConfirmOverlay { get; init; }
    public bool PlayWithoutOverlay { get; init; }
    public bool VerifyFirst { get; init; }
    public bool RequireVerified { get; init; }
}

/// <summary>What is about to run.</summary>
/// <param name="Folder">The base layer's folder; the working directory.</param>
/// <param name="ExecutablePath">Absolute.</param>
/// <param name="Overlay">The overlay on the folder, if any.</param>
public sealed record LaunchPlan(
    GameEntity Game,
    string Folder,
    string ExecutablePath,
    string? ExecutableRelative,
    string? ActionName,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> Warnings,
    OverlayManifest? Overlay,
    VerificationResult? Verification);

public sealed record LaunchPreparation(LaunchPlan? Plan, LaunchBlock? Block)
{
    public bool CanLaunch => Plan != null;
}

/// <param name="ExitCode">What the game exited with, when the runner knows.</param>
public sealed record GameRunResult(int? ExitCode = null);

/// <summary>
/// Starts the program of a prepared <see cref="LaunchPlan"/> and returns when the game has exited (the
/// launcher's adapter: the SDK's process execution, bridges, compatibility runner). Throws when it can't start.
/// </summary>
public interface IGameRunner
{
    Task<GameRunResult> RunAsync(LaunchPlan plan, DateTime? lastRunEnded, CancellationToken cancellationToken);
}

/// <summary>Tracks play time in records.db.</summary>
public interface IPlayTracker
{
    /// <summary>Starts a session; null when there's no such record.</summary>
    Task<Guid?> StartAsync(Guid recordId, string? deviceId, CancellationToken cancellationToken = default);

    /// <summary>Ends it and adds it to the record's play time and last played.</summary>
    Task EndAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>When the game's last ended session ended.</summary>
    Task<DateTime?> LastEndedAsync(Guid recordId, CancellationToken cancellationToken = default);
}

/// <param name="Started">The runner was started.</param>
/// <param name="Played">How long the session lasted.</param>
/// <param name="Lineage">The save-lineage entries this launch added (before and after).</param>
public sealed record LaunchResult(
    bool Started,
    int? ExitCode,
    TimeSpan Played,
    LaunchBlock? Block,
    string? Error,
    Guid? SessionId,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<SaveLineageEntry> Lineage);

/// <summary>
/// The local-first launch engine: everything it takes to play a game that's on this computer, with no server and
/// none of a server's scripts. It checks the game can run (state, folder, program), puts Unix execute bits
/// back, applies the safety guard (an overlay is never left on, nor applied to, a game with Denuvo-class DRM or
/// a kernel anti-cheat), keeps the overlay's files apart from the base's, optionally verifies the files against
/// their <c>lapis-tree-v1</c> hash, tracks play time and last played in records.db, snapshots the saves into a
/// lineage before and after, and hands the final process start to an <see cref="IGameRunner"/>.
/// </summary>
public sealed class GameLauncher(
    ICatalogService catalog,
    IGameRecordRegistrar registrar,
    IPlayTracker plays,
    IEnumerable<IOverlayProvider> overlays,
    IOverlayPreferences preferences,
    IInstallVerifier? verifier = null,
    ISaveLineageStore? lineage = null,
    ISaveStateReader? saves = null,
    IFileModes? modes = null,
    TimeProvider? time = null,
    ILogger<GameLauncher>? logger = null)
{
    private readonly IReadOnlyList<IOverlayProvider> _overlays = overlays.ToList();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    /// Checks the game can be started and works out how, changing nothing except what a staged game's
    /// <see cref="LaunchRequest.ConfigureFirst"/> asks for. <see cref="LaunchPreparation.Block"/> says why not.
    /// </summary>
    public async Task<LaunchPreparation> PrepareAsync(LaunchRequest request, CancellationToken cancellationToken = default)
    {
        var game = await catalog.GetAsync(request.RecordId, cancellationToken).ConfigureAwait(false);

        if (game == null)
            return Blocked(LaunchBlockKind.NotFound, "That game isn't in your library.");

        if (game.State == GameState.Running)
            return Blocked(LaunchBlockKind.AlreadyRunning, $"{game.Title} is already running.");

        if (game.State.IsTransferring())
            return Blocked(LaunchBlockKind.NotInstalled, $"{game.Title} is still being downloaded.");

        if (!game.State.HasFiles() && game.State != GameState.Broken || game.Install == null || string.IsNullOrWhiteSpace(game.Install.Directory))
            return Blocked(LaunchBlockKind.NotInstalled, $"{game.Title} isn't installed on this computer.");

        var folder = game.Install.Directory;
        var warnings = new List<string>();

        if (!Directory.Exists(folder))
        {
            await registrar.SetStateAsync(game.Id, GameState.Broken, $"The game's folder isn't there any more: {folder}", cancellationToken).ConfigureAwait(false);
            return Blocked(LaunchBlockKind.FolderMissing, $"{game.Title}'s folder isn't there any more: {folder}");
        }

        // Staged: the player's Configure & Play, or Play without an overlay, settles it
        if (game.State == GameState.Staged)
        {
            if (!request.ConfigureFirst && !request.PlayWithoutOverlay)
                return Blocked(LaunchBlockKind.NeedsSetup, $"{game.Title} needs setup first.", NotesOf(game));

            var configured = await ConfigureAsync(game, request, warnings, cancellationToken).ConfigureAwait(false);

            if (configured.Block != null)
                return new LaunchPreparation(null, configured.Block);

            game = await catalog.GetAsync(game.Id, cancellationToken).ConfigureAwait(false) ?? game;
        }

        // The overlay on a protected game comes off; the originals go back
        var overlay = await SettleOverlayAsync(game, request, warnings, cancellationToken).ConfigureAwait(false);

        var program = ResolveProgram(game, folder, request);

        if (program == null)
            return Blocked(LaunchBlockKind.NoExecutable, $"Nothing in {folder} can be run. Choose a program for {game.Title}.");

        VerificationResult? verification = null;

        if (request.VerifyFirst && verifier != null)
        {
            verification = await verifier.VerifyAsync(game, null, cancellationToken).ConfigureAwait(false);

            if (verification.Status == VerificationStatus.Mismatch)
            {
                var summary = InstallVerificationService.Summarize(verification);

                if (request.RequireVerified)
                    return Blocked(LaunchBlockKind.VerificationFailed, $"{game.Title}'s files don't match their fingerprint. {summary}", verification.Changed.Concat(verification.Removed).Take(10).ToList());

                warnings.Add($"Files don't match their fingerprint. {summary}");
            }
        }

        if (PosixExecutableBits.Ensure(program.Value.Full, modes))
        {
            warnings.Add($"Restored the execute permission on {program.Value.Relative ?? Path.GetFileName(program.Value.Full)}.");
            _logger.LogInformation("[Launch] Restored +x on {Program}", program.Value.Full);
        }

        var plan = new LaunchPlan(game, folder, program.Value.Full, program.Value.Relative, request.ActionName, request.Arguments, warnings, overlay, verification);

        return new LaunchPreparation(plan, null);
    }

    /// <summary>Prepares and, when it can run, plays the game: sessions, state, saves lineage, then the runner.</summary>
    public async Task<LaunchResult> LaunchAsync(LaunchRequest request, IGameRunner runner, CancellationToken cancellationToken = default)
    {
        var preparation = await PrepareAsync(request, cancellationToken).ConfigureAwait(false);

        if (preparation.Plan is not { } plan)
            return new LaunchResult(false, null, TimeSpan.Zero, preparation.Block, preparation.Block?.Message, null, [], []);

        var game = plan.Game;
        var entries = new List<SaveLineageEntry>();
        var lastEnded = await SafeAsync(() => plays.LastEndedAsync(game.Id, cancellationToken), null).ConfigureAwait(false);

        // What the saves are like going in; a change since the last run was made outside Lapis
        var before = await SnapshotAsync(game, plan.Folder, request.DeviceId, "found changed before launch", entries, cancellationToken).ConfigureAwait(false);

        Guid? session = await SafeAsync(() => plays.StartAsync(game.Id, request.DeviceId, cancellationToken), (Guid?)null).ConfigureAwait(false);
        var started = _time.GetUtcNow();

        var state = await registrar.SetStateAsync(game.Id, GameState.Running, null, cancellationToken).ConfigureAwait(false);

        if (!state.Applied)
        {
            if (session is { } orphan)
                await SafeAsync(() => plays.EndAsync(orphan, CancellationToken.None)).ConfigureAwait(false);

            var block = new LaunchBlock(LaunchBlockKind.AlreadyRunning, state.Reason ?? GameStateTransitions.Describe(state.From, GameState.Running));
            return new LaunchResult(false, null, TimeSpan.Zero, block, block.Message, null, plan.Warnings, entries);
        }

        int? exitCode = null;
        string? error = null;
        var ran = false;

        try
        {
            _logger.LogInformation("[Launch] Running {Title} ({Program})", game.Title, plan.ExecutablePath);

            ran = true;
            exitCode = (await runner.RunAsync(plan, lastEnded, cancellationToken).ConfigureAwait(false)).ExitCode;
        }
        catch (OperationCanceledException)
        {
            error = "Cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Launch] {Title} failed to run", game.Title);
            error = ex.Message;
        }
        finally
        {
            if (session is { } id)
                await SafeAsync(() => plays.EndAsync(id, CancellationToken.None)).ConfigureAwait(false);

            await registrar.SetStateAsync(game.Id, GameState.Installed, null, CancellationToken.None).ConfigureAwait(false);
        }

        // What the saves are like coming out, a child of what they were going in
        await SnapshotAsync(game, plan.Folder, request.DeviceId, null, entries, CancellationToken.None, before).ConfigureAwait(false);

        return new LaunchResult(ran, exitCode, _time.GetUtcNow() - started, null, error, session, plan.Warnings, entries);
    }

    /// <summary>
    /// Configure &amp; Play for a staged game: applies the default overlay when the guard and the plan allow it (or
    /// the player confirmed it), or does nothing for <see cref="LaunchRequest.PlayWithoutOverlay"/>, then makes the
    /// game <see cref="GameState.Installed"/>. A protected game's overlay is never applied, confirmed or not.
    /// </summary>
    private async Task<LaunchPreparation> ConfigureAsync(GameEntity game, LaunchRequest request, List<string> warnings, CancellationToken cancellationToken)
    {
        var folder = game.Install!.Directory;
        var inspection = InstallInspector.Inspect(folder, game.Title, cancellationToken);
        var protection = InstallInspector.Merge(game.Metadata.Protection, inspection.Protection);

        if (request.ExecutablePath != null)
            await registrar.SetExecutableAsync(game.Id, request.ExecutablePath, cancellationToken).ConfigureAwait(false);
        else if (string.IsNullOrWhiteSpace(game.Install.ExecutablePath) && inspection.Primary is { } primary)
            await registrar.SetExecutableAsync(game.Id, primary.RelativePath, cancellationToken).ConfigureAwait(false);

        if (!request.PlayWithoutOverlay && inspection.UsesSteamApi)
        {
            var guard = OverlayGuard.Check(protection);
            var provider = ProviderFor(preferences.DefaultProvider);

            if (guard.Blocked)
            {
                return new LaunchPreparation(null, new LaunchBlock(LaunchBlockKind.NeedsSetup,
                    $"Check first: {guard.Reason} Play it without an overlay if it runs with Steam.", [guard.Reason!]));
            }

            if (provider == null || !provider.IsConfigured)
            {
                return new LaunchPreparation(null, new LaunchBlock(LaunchBlockKind.NeedsSetup,
                    provider == null ? "This game talks to Steam: choose an overlay for it, or play it without one." : $"{provider.DisplayName} isn't set up yet."));
            }

            var withProtection = game with { Metadata = game.Metadata with { Protection = protection } };
            var plan = await provider.PlanAsync(withProtection, preferences.ProfileFor(game), cancellationToken).ConfigureAwait(false);

            if (plan.Safety == OverlaySafety.Blocked || plan.Safety == OverlaySafety.AskFirst && !request.ConfirmOverlay)
            {
                return new LaunchPreparation(null, new LaunchBlock(LaunchBlockKind.NeedsSetup,
                    plan.Safety == OverlaySafety.Blocked ? $"Check first: {plan.Reason}" : $"Confirm the {provider.DisplayName} overlay: {plan.Reason}", [plan.Reason]));
            }

            if (plan.Safety is OverlaySafety.Automatic or OverlaySafety.AskFirst)
            {
                var result = await provider.ApplyAsync(withProtection, plan, cancellationToken).ConfigureAwait(false);

                if (!result.Succeeded)
                    return new LaunchPreparation(null, new LaunchBlock(LaunchBlockKind.NeedsSetup, $"The {provider.DisplayName} overlay couldn't be applied: {result.Error}"));

                await registrar.SetOverlayLayerAsync(game.Id, provider.Key,
                    new OverlayLayerRecord(provider.Key, folder, result.Manifest?.Version, result.OverlayTreeHash ?? result.Manifest?.TreeHash), cancellationToken).ConfigureAwait(false);
            }
        }

        var change = await registrar.SetStateAsync(game.Id, GameState.Installed, null, cancellationToken).ConfigureAwait(false);

        return change.Applied
            ? new LaunchPreparation(null, null)
            : new LaunchPreparation(null, new LaunchBlock(LaunchBlockKind.NeedsSetup, change.Reason ?? GameStateTransitions.Describe(change.From, GameState.Installed)));
    }

    /// <summary>
    /// Keeps an overlay and the guard in step at launch: an overlay on a game whose protection blocks one is taken
    /// off (the base's originals go back), and an overlay the game keeps is applied again so the player's current
    /// name, DLC and controller choices are in it.
    /// </summary>
    private async Task<OverlayManifest?> SettleOverlayAsync(GameEntity game, LaunchRequest request, List<string> warnings, CancellationToken cancellationToken)
    {
        var folder = game.Install!.Directory;
        var present = _overlays.Select(p => (Provider: p, Manifest: p.Current(game))).Where(x => x.Manifest != null).ToList();

        if (present.Count == 0)
            return null;

        var protection = InstallInspector.Merge(game.Metadata.Protection, InstallInspector.Inspect(folder, game.Title, cancellationToken).Protection);
        var guard = OverlayGuard.Check(protection);
        OverlayManifest? remaining = null;

        foreach (var (provider, current) in present)
        {
            var manifest = current;

            if (guard.Blocked || request.PlayWithoutOverlay)
            {
                var result = await provider.RemoveAsync(game, cancellationToken).ConfigureAwait(false);

                if (result.Succeeded)
                {
                    await registrar.SetOverlayLayerAsync(game.Id, provider.Key, null, cancellationToken).ConfigureAwait(false);
                    warnings.Add(guard.Blocked
                        ? $"Took the {provider.DisplayName} overlay off: {guard.Reason}"
                        : $"Played without the {provider.DisplayName} overlay.");
                }
                else
                {
                    warnings.Add($"The {provider.DisplayName} overlay couldn't be taken off: {result.Error}");
                    remaining ??= manifest;
                }

                continue;
            }

            try
            {
                var profile = preferences.ProfileFor(game);
                var plan = await provider.PlanAsync(game, profile, cancellationToken).ConfigureAwait(false);

                if (plan.Safety is OverlaySafety.Automatic or OverlaySafety.AskFirst && provider.IsConfigured)
                {
                    var refreshed = await provider.ApplyAsync(game, plan, cancellationToken).ConfigureAwait(false);

                    if (!refreshed.Succeeded)
                        warnings.Add($"The {provider.DisplayName} overlay couldn't be refreshed: {refreshed.Error}");
                    else
                        manifest = refreshed.Manifest ?? manifest;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"The {provider.DisplayName} overlay couldn't be refreshed: {ex.Message}");
            }

            remaining ??= manifest;
        }

        return remaining;
    }

    private IOverlayProvider? ProviderFor(string? key)
        => key == null ? null : _overlays.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The program to run: the request's, else the one recorded for the game, else the inspector's best.</summary>
    private static (string Full, string? Relative)? ResolveProgram(GameEntity game, string folder, LaunchRequest request)
    {
        foreach (var candidate in new[] { request.ExecutablePath, game.Install?.ExecutablePath })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            var full = Path.IsPathRooted(candidate) ? candidate : Path.Combine(folder, candidate.Replace('/', Path.DirectorySeparatorChar));

            if (File.Exists(full))
                return (full, Path.IsPathRooted(candidate) ? null : candidate.Replace('\\', '/'));
        }

        if (request.ExecutablePath == null && InstallInspector.Inspect(folder, game.Title).Primary is { } found)
            return (Path.Combine(folder, found.RelativePath.Replace('/', Path.DirectorySeparatorChar)), found.RelativePath);

        return null;
    }

    private async Task<SaveStateSnapshot?> SnapshotAsync(GameEntity game, string folder, string? deviceId, string? note, List<SaveLineageEntry> entries, CancellationToken cancellationToken, SaveStateSnapshot? previous = null)
    {
        if (lineage == null || saves == null)
            return null;

        try
        {
            var snapshot = await saves.ReadAsync(game, folder, cancellationToken).ConfigureAwait(false);

            if (snapshot == null)
                return null;

            var head = await lineage.HeadAsync(game.Id, cancellationToken).ConfigureAwait(false);

            // Going in: only when it differs from the last recorded state; coming out: when it differs from going in
            if (previous != null ? snapshot.Fingerprint == previous.Fingerprint : head != null && head.SaveId == snapshot.Fingerprint)
                return snapshot;

            var entry = new SaveLineageEntry("local", snapshot.Fingerprint, head?.SaveId, deviceId, snapshot.NewestWrite == DateTime.MinValue ? _time.GetUtcNow().UtcDateTime : snapshot.NewestWrite);

            if (previous == null && head == null)
                note = "first seen";

            if (await lineage.AppendAsync(game.Id, entry, note, cancellationToken).ConfigureAwait(false))
                entries.Add(entry);

            return snapshot;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The lineage is a record; the game still runs
            _logger.LogWarning(ex, "[Launch] {Title}'s save lineage couldn't be updated", game.Title);
            return null;
        }
    }

    private static IReadOnlyList<string> NotesOf(GameEntity game)
        => string.IsNullOrWhiteSpace(game.StateDetail) ? [] : [game.StateDetail!];

    private static LaunchPreparation Blocked(LaunchBlockKind kind, string message, IReadOnlyList<string>? details = null)
        => new(null, new LaunchBlock(kind, message, details));

    private async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[Launch] A record couldn't be updated");
        }
    }

    private async Task<T> SafeAsync<T>(Func<Task<T>> action, T fallback)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[Launch] A record couldn't be updated");
            return fallback;
        }
    }
}
