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
}

public enum OverlaySafety
{
    /// <summary>Safe to apply automatically.</summary>
    Automatic,

    /// <summary>May work; the player confirms first.</summary>
    AskFirst,

    /// <summary>Never apply (anti-cheat, invasive DRM, unsupported).</summary>
    Blocked,
}

/// <param name="Files">Relative paths it would write, with the file each replaces (if any).</param>
public sealed record OverlayPlan(
    string ProviderKey,
    OverlaySafety Safety,
    string Reason,
    IReadOnlyList<OverlayFileChange> Files)
{
    public static OverlayPlan Blocked(string providerKey, string reason) => new(providerKey, OverlaySafety.Blocked, reason, []);

    /// <summary>The safety a plan must have given what's known about the game's protection.</summary>
    public static OverlaySafety SafetyFor(ProtectionInfo protection, OverlaySafety wanted)
        => protection.BlocksAutomaticOverlay ? OverlaySafety.Blocked
           : protection.RequiresCaution && wanted == OverlaySafety.Automatic ? OverlaySafety.AskFirst
           : wanted;
}

public sealed record OverlayFileChange(string RelativePath, bool ReplacesOriginal);

public sealed record OverlayResult(bool Succeeded, string? Error = null, string? OverlayTreeHash = null);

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
