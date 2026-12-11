using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Core.Acquisition.Pipeline;

public enum StepOutcomeKind
{
    Done,

    /// <summary>Nothing to do here (no Steam API library, so no overlay).</summary>
    Skipped,

    /// <summary>It worked, but the game needs the player before it can play: it stays <see cref="GameState.Staged"/>.</summary>
    NeedsSetup,

    Failed,
}

public sealed record StepOutcome(StepOutcomeKind Kind, string? Message = null, TransferError? Error = null)
{
    public static readonly StepOutcome Done = new(StepOutcomeKind.Done);

    public static StepOutcome Skipped(string? why = null) => new(StepOutcomeKind.Skipped, why);

    public static StepOutcome NeedsSetup(string what) => new(StepOutcomeKind.NeedsSetup, what);

    public static StepOutcome Failed(string code, string message, bool retryable = true, string? action = null)
        => new(StepOutcomeKind.Failed, message, new TransferError(code, message, retryable, action));
}

/// <summary>What the steps share while one game goes through the pipeline.</summary>
public sealed class PipelineContext(TransferJob job, GameEntity game, string destination)
{
    public TransferJob Job { get; } = job;

    /// <summary>The record as the steps last saw it; steps call <see cref="RefreshAsync"/> after writing to it.</summary>
    public GameEntity Game { get; set; } = game;

    /// <summary>The folder the files were delivered to.</summary>
    public string Destination { get; } = destination;

    public InstallInspection? Inspection { get; set; }

    public List<string> NeedsSetup { get; } = [];

    public List<string> Warnings { get; } = [];

    /// <summary>Reads the record again (set by the pipeline).</summary>
    public Func<CancellationToken, Task>? Refresh { get; set; }

    public Task RefreshAsync(CancellationToken cancellationToken) => Refresh?.Invoke(cancellationToken) ?? Task.CompletedTask;

    /// <summary>The protection the store gave plus what the files show.</summary>
    public ProtectionInfo Protection => InstallInspector.Merge(Game.Metadata.Protection, Inspection?.Protection ?? ProtectionInfo.None);
}

/// <summary>One idempotent, resumable stage after a game's files arrive. A step that fails leaves the game staged with its error, never an invisible folder.</summary>
public interface IPostAcquisitionStep
{
    /// <summary>Stable name, in logs and errors (<c>register</c>, <c>metadata</c>, <c>inspect</c>...).</summary>
    string Name { get; }

    /// <summary>What the card says while it runs.</summary>
    string Label { get; }

    Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken);
}

/// <param name="FinalState"><see cref="GameState.Installed"/>, or <see cref="GameState.Staged"/> when the game needs setup (or a step failed).</param>
/// <param name="Detail">Why it's staged (the setup notes, or the error), else null.</param>
public sealed record PipelineResult(
    bool Succeeded,
    GameState FinalState,
    string? Detail,
    IReadOnlyList<string> NeedsSetup,
    IReadOnlyList<string> Warnings,
    TransferError? Error,
    string? FailedStep);

/// <param name="Index">Zero-based position of the running step.</param>
public sealed record PipelineProgress(int Index, int Count, string Step, string Label)
{
    public double Fraction => Count == 0 ? 1 : (double)Index / Count;
}

/// <summary>
/// The one sequence every acquisition driver's files go through (a depot tool, a server download, a peer
/// swarm): register the install, cache metadata and artwork, inspect (programs, DRM, anti-cheat), restore
/// Unix execute bits, fingerprint the base layer, apply the default overlay when it's safe, and settle the state
/// as <see cref="GameState.Installed"/> or <see cref="GameState.Staged"/> with what needs the player.
/// Steps run in order; the first failure stops it. Cancellation propagates.
/// </summary>
public sealed class PostAcquisitionPipeline(IReadOnlyList<IPostAcquisitionStep> steps, ILogger? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public IReadOnlyList<IPostAcquisitionStep> Steps { get; } = steps;

    public async Task<PipelineResult> RunAsync(PipelineContext context, IProgress<PipelineProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var step = Steps[i];
            progress?.Report(new PipelineProgress(i, Steps.Count, step.Name, step.Label));

            StepOutcome outcome;

            try
            {
                outcome = await step.RunAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Pipeline] {Step} failed for {Title}", step.Name, context.Game.Title);
                outcome = StepOutcome.Failed($"pipeline.{step.Name}", $"{step.Label} failed: {ex.Message}");
            }

            switch (outcome.Kind)
            {
                case StepOutcomeKind.Failed:
                    _logger.LogWarning("[Pipeline] {Title}: {Step} failed ({Code}): {Message}", context.Game.Title, step.Name, outcome.Error?.Code, outcome.Message);

                    return new PipelineResult(false, GameState.Staged, outcome.Message, context.NeedsSetup.ToList(), context.Warnings.ToList(), outcome.Error, step.Name);

                case StepOutcomeKind.NeedsSetup when !string.IsNullOrWhiteSpace(outcome.Message):
                    context.NeedsSetup.Add(outcome.Message);
                    break;
            }
        }

        progress?.Report(new PipelineProgress(Steps.Count, Steps.Count, "done", "Done"));

        var state = context.NeedsSetup.Count == 0 ? GameState.Installed : GameState.Staged;
        var detail = context.NeedsSetup.Count == 0 ? null : string.Join(" ", context.NeedsSetup);

        return new PipelineResult(true, state, detail, context.NeedsSetup.ToList(), context.Warnings.ToList(), null, null);
    }
}

/// <summary>The default sequence, wired to the ports a host supplies.</summary>
public static class PipelineSteps
{
    public static PostAcquisitionPipeline Default(
        IGameRecordRegistrar registrar,
        ICatalogService catalog,
        IGameMetadataStore metadata,
        IMetadataCacher? cacher,
        ITreeHasher? hasher,
        IEnumerable<IOverlayProvider> overlays,
        IOverlayPreferences? preferences,
        IFileModes? modes = null,
        TimeProvider? time = null,
        ILogger? logger = null)
        => new(
        [
            new RegisterInstallStep(registrar, time ?? TimeProvider.System),
            new CacheMetadataStep(cacher),
            new InspectInstallStep(registrar, metadata),
            new RestorePermissionsStep(modes),
            new TreeHashStep(registrar, hasher),
            new OverlayStep(registrar, overlays.ToList(), preferences ?? StaticOverlayPreferences.Default),
            new SettleStateStep(registrar),
        ], logger);
}

/// <summary>Turns a transfer's folder into the record's base layer; the game is <see cref="GameState.Staged"/> from here.</summary>
internal sealed class RegisterInstallStep(IGameRecordRegistrar registrar, TimeProvider time) : IPostAcquisitionStep
{
    public string Name => "register";
    public string Label => "Registering the install";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var folder = context.Destination;

        if (!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            return StepOutcome.Failed("folder.empty", $"{context.Game.Title} finished, but nothing is in {folder}.",
                action: "Check where the tool writes the game, then retry.");
        }

        await registrar.RegisterInstallAsync(context.Game.Id, new InstallRegistration(folder, InstalledOn: time.GetUtcNow().UtcDateTime), cancellationToken).ConfigureAwait(false);

        var change = await registrar.SetStateAsync(context.Game.Id, GameState.Staged, "Setting up", cancellationToken).ConfigureAwait(false);

        if (!change.Applied)
            return StepOutcome.Failed("state.refused", change.Reason ?? GameStateTransitions.Describe(change.From, change.To), retryable: false);

        await context.RefreshAsync(cancellationToken).ConfigureAwait(false);
        return StepOutcome.Done;
    }
}

/// <summary>Makes sure the page's metadata and pictures are on disk. Offline is a warning, never a failure.</summary>
internal sealed class CacheMetadataStep(IMetadataCacher? cacher) : IPostAcquisitionStep
{
    public string Name => "metadata";
    public string Label => "Saving artwork and details";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        if (cacher != null)
        {
            try
            {
                await cacher.CacheAsync(context.Game, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Warnings.Add($"Artwork and details couldn't be fetched: {ex.Message}");
            }
        }

        await context.RefreshAsync(cancellationToken).ConfigureAwait(false);

        var missing = context.Game.Artwork.MissingLocally();

        if (missing.Count > 0)
            context.Warnings.Add($"No local {string.Join(", ", missing.Select(k => k.ToString().ToLowerInvariant()))} artwork yet.");

        return StepOutcome.Done;
    }
}

/// <summary>Finds the programs, notes DRM and anti-cheat the files show, and records the primary executable.</summary>
internal sealed class InspectInstallStep(IGameRecordRegistrar registrar, IGameMetadataStore metadata) : IPostAcquisitionStep
{
    public string Name => "inspect";
    public string Label => "Scanning the files";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var game = context.Game;
        var inspection = InstallInspector.Inspect(context.Destination, game.Title, cancellationToken);
        context.Inspection = inspection;

        // What the files give away joins what the store said: a title with either is Check first
        var merged = InstallInspector.Merge(game.Metadata.Protection, inspection.Protection);

        if (!merged.Equals(game.Metadata.Protection))
        {
            await metadata.SaveAsync(game.Id, game.Metadata with { Protection = merged }, [], replace: true, cancellationToken).ConfigureAwait(false);
            await context.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }

        var kept = game.Install?.ExecutablePath;
        var keptStillThere = !string.IsNullOrWhiteSpace(kept)
                             && File.Exists(Path.IsPathRooted(kept) ? kept : Path.Combine(context.Destination, kept));

        if (inspection.Primary is { } primary)
        {
            if (!keptStillThere)
                await registrar.SetExecutableAsync(game.Id, primary.RelativePath, cancellationToken).ConfigureAwait(false);

            return StepOutcome.Done;
        }

        if (keptStillThere)
            return StepOutcome.Done;

        return StepOutcome.NeedsSetup("No program to start was found in the folder: choose one.");
    }
}

/// <summary><c>lapis-tree-v1</c> ignores file modes, so programs arriving from Windows lose their execute bits on Linux.</summary>
internal sealed class RestorePermissionsStep(IFileModes? modes) : IPostAcquisitionStep
{
    public string Name => "permissions";
    public string Label => "Restoring execute permissions";

    public Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var fileModes = modes ?? UnixFileModes.Instance;

        if (!fileModes.IsSupported)
            return Task.FromResult(StepOutcome.Skipped("Windows files have no execute bit."));

        var programs = context.Inspection?.Executables
            .Where(e => e.Platform != ExecutablePlatform.Windows)
            .Select(e => e.RelativePath)
            .ToList() ?? [];

        var changed = PosixExecutableBits.Restore(context.Destination, programs, fileModes, cancellationToken);

        return Task.FromResult(changed.Count > 0 ? StepOutcome.Done : StepOutcome.Skipped("Already executable."));
    }
}

/// <summary>Fingerprints the base layer before any overlay touches it, so peers swarm the same base.</summary>
internal sealed class TreeHashStep(IGameRecordRegistrar registrar, ITreeHasher? hasher) : IPostAcquisitionStep
{
    public string Name => "hash";
    public string Label => "Fingerprinting the files";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        if (hasher == null)
            return StepOutcome.Skipped("No hasher.");

        var existing = context.Game.Install?.TreeHash;

        // A resume doesn't hash again what's already recorded for this folder
        if (!string.IsNullOrEmpty(existing) && string.Equals(context.Game.Install?.Directory, context.Destination, StringComparison.Ordinal))
            return StepOutcome.Skipped("Already fingerprinted.");

        try
        {
            var summary = await hasher.HashAsync(context.Destination, writeTreeFile: true, cancellationToken).ConfigureAwait(false);
            await registrar.SetBaseTreeHashAsync(context.Game.Id, context.Destination, summary.Root, cancellationToken).ConfigureAwait(false);
            await context.RefreshAsync(cancellationToken).ConfigureAwait(false);

            return StepOutcome.Done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The game still plays without an identity; swarming and verifying wait until it can be hashed
            context.Warnings.Add($"The files couldn't be fingerprinted: {ex.Message}");
            return StepOutcome.Skipped(ex.Message);
        }
    }
}

/// <summary>
/// Applies the default overlay when that's safe and configured; otherwise says what the player has to decide. A
/// title with DRM or anti-cheat that blocks an emulator never gets one: the guard is here, before any provider
/// is asked, and again inside each provider.
/// </summary>
internal sealed class OverlayStep(IGameRecordRegistrar registrar, IReadOnlyList<IOverlayProvider> providers, IOverlayPreferences preferences) : IPostAcquisitionStep
{
    public string Name => "overlay";
    public string Label => "Setting up the overlay";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var inspection = context.Inspection;

        if (inspection is { UsesSteamApi: false })
            return StepOutcome.Skipped("Doesn't use the Steam API: no overlay needed.");

        var guard = OverlayGuard.Check(context.Protection);

        if (guard.Blocked)
            return StepOutcome.NeedsSetup($"Check first: {guard.Reason}");

        var wanted = preferences.DefaultProvider;
        var provider = wanted == null ? null : providers.FirstOrDefault(p => string.Equals(p.Key, wanted, StringComparison.OrdinalIgnoreCase));

        if (provider == null || !provider.IsConfigured)
        {
            return StepOutcome.NeedsSetup(provider == null
                ? "This game talks to Steam: choose an overlay for it, or run it with Steam."
                : $"{provider.DisplayName} isn't set up yet: install its files, then Configure & Play.");
        }

        var profile = preferences.ProfileFor(context.Game);
        var plan = await provider.PlanAsync(context.Game, profile, cancellationToken).ConfigureAwait(false);

        switch (plan.Safety)
        {
            case OverlaySafety.NotApplicable:
                return StepOutcome.Skipped(plan.Reason);

            case OverlaySafety.Blocked:
                return StepOutcome.NeedsSetup($"Check first: {plan.Reason}");

            case OverlaySafety.AskFirst:
                return StepOutcome.NeedsSetup($"Confirm the {provider.DisplayName} overlay first: {plan.Reason}");
        }

        if (!preferences.AutoApply)
            return StepOutcome.NeedsSetup($"The {provider.DisplayName} overlay isn't applied automatically: Configure & Play.");

        var result = await provider.ApplyAsync(context.Game, plan, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return StepOutcome.Failed("overlay.apply", $"The {provider.DisplayName} overlay couldn't be applied: {result.Error}",
                action: "If your antivirus blocked the write, allow the game's folder, then retry.");
        }

        await registrar.SetOverlayLayerAsync(context.Game.Id, provider.Key,
            new OverlayLayerRecord(provider.Key, context.Destination, result.Manifest?.Version, result.OverlayTreeHash ?? result.Manifest?.TreeHash), cancellationToken).ConfigureAwait(false);

        await context.RefreshAsync(cancellationToken).ConfigureAwait(false);
        return StepOutcome.Done;
    }
}

/// <summary>Settles the state: <see cref="GameState.Installed"/> when nothing needs the player, else <see cref="GameState.Staged"/> with what does.</summary>
internal sealed class SettleStateStep(IGameRecordRegistrar registrar) : IPostAcquisitionStep
{
    public string Name => "settle";
    public string Label => "Finishing";

    public async Task<StepOutcome> RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var target = context.NeedsSetup.Count == 0 ? GameState.Installed : GameState.Staged;
        var detail = context.NeedsSetup.Count == 0 ? null : string.Join(" ", context.NeedsSetup);

        var change = await registrar.SetStateAsync(context.Game.Id, target, detail, cancellationToken).ConfigureAwait(false);

        if (!change.Applied)
            return StepOutcome.Failed("state.refused", change.Reason ?? GameStateTransitions.Describe(change.From, target), retryable: false);

        await context.RefreshAsync(cancellationToken).ConfigureAwait(false);
        return StepOutcome.Done;
    }
}
