using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Overlays;

/// <summary>
/// Applies an overlay (an emulator such as Lapis GBE, a fix, a mod) over a game's hashed base layer. Overlay files
/// are their own layer: the base's originals go to <c>.lapis-vanilla/</c>, so two peers with different overlays
/// still share one base.
/// </summary>
public interface IOverlayProvider
{
    /// <summary>Stable key (<c>lapis-gbe</c>).</summary>
    string Key { get; }

    string DisplayName { get; }

    /// <summary>
    /// What applying it to <paramref name="game"/> would do, without doing it. Never offers an automatic plan for
    /// a game whose protection blocks it (<see cref="ProtectionInfo.BlocksAutomaticOverlay"/>).
    /// </summary>
    Task<OverlayPlan> PlanAsync(GameEntity game, GameRuntimeProfile profile, CancellationToken cancellationToken = default);

    Task<OverlayResult> ApplyAsync(GameEntity game, OverlayPlan plan, CancellationToken cancellationToken = default);

    /// <summary>Puts the base's original files back.</summary>
    Task<OverlayResult> RemoveAsync(GameEntity game, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the provider has what it applies (its emulator files are installed). A game that needs an overlay
    /// and has no configured provider is left <c>Staged</c> with a "choose an overlay" note.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    /// The overlay this provider has applied to the game's folder, if any (read from the folder, never the
    /// network), so a launch and a verification can tell base files from overlay files.
    /// </summary>
    OverlayManifest? Current(GameEntity game);
}

public enum OverlaySafety
{
    /// <summary>Safe to apply automatically.</summary>
    Automatic,

    /// <summary>May work; the player confirms first.</summary>
    AskFirst,

    /// <summary>Never apply (anti-cheat, invasive DRM, unsupported).</summary>
    Blocked,

    /// <summary>Nothing for it to do here (no Steam API library to replace); the game needs no overlay.</summary>
    NotApplicable,
}

/// <param name="Files">Relative paths it would write, with the file each replaces (if any).</param>
public sealed record OverlayPlan(
    string ProviderKey,
    OverlaySafety Safety,
    string Reason,
    IReadOnlyList<OverlayFileChange> Files)
{
    /// <summary>The identity, DLC and controller choices the plan was made with, for <see cref="IOverlayProvider.ApplyAsync"/>.</summary>
    public GameRuntimeProfile? Profile { get; init; }

    public static OverlayPlan Blocked(string providerKey, string reason) => new(providerKey, OverlaySafety.Blocked, reason, []);

    public static OverlayPlan NotApplicable(string providerKey, string reason) => new(providerKey, OverlaySafety.NotApplicable, reason, []);

    /// <summary>The safety a plan must have given what's known about the game's protection.</summary>
    public static OverlaySafety SafetyFor(ProtectionInfo protection, OverlaySafety wanted)
        => protection.BlocksAutomaticOverlay ? OverlaySafety.Blocked
           : protection.RequiresCaution && wanted == OverlaySafety.Automatic ? OverlaySafety.AskFirst
           : wanted;
}

public sealed record OverlayFileChange(string RelativePath, bool ReplacesOriginal);

/// <param name="OverlayTreeHash">A hash of the overlay's files alone, to compare two peers' overlays.</param>
/// <param name="Manifest">What the overlay layer now consists of (null after a removal).</param>
public sealed record OverlayResult(bool Succeeded, string? Error = null, string? OverlayTreeHash = null, OverlayManifest? Manifest = null);

/// <summary>What a game runs as: the identity, DLC and controller choices an overlay provider applies.</summary>
public sealed record GameRuntimeProfile
{
    public string? PlayerName { get; init; }
    public string? SteamId { get; init; }
    public bool UnlockAllDlc { get; init; } = true;
    public int? PrimaryController { get; init; }
    public bool IsolateController { get; init; }

    /// <summary>Run with no network access (a sandbox), where the platform supports it.</summary>
    public bool Sandbox { get; init; }

    public string? Language { get; init; }
}
