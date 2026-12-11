using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Overlays;

namespace Lapis.Launcher.Core.Acquisition.Pipeline;

/// <summary>Fetches a game's metadata and pictures into records.db and the local media folder (Steam's store, a server's media).</summary>
public interface IMetadataCacher
{
    /// <summary>Caches what it can for <paramref name="game"/>; throws (the pipeline warns) when it can't reach its source.</summary>
    Task CacheAsync(GameEntity game, CancellationToken cancellationToken = default);
}

/// <param name="Root"><c>tree:blake3:{hex}</c> of the base layer.</param>
public sealed record TreeHashSummary(string Root, int FileCount, long TotalBytes);

/// <summary>Computes a folder's <c>lapis-tree-v1</c> hash (Services, with BLAKE3).</summary>
public interface ITreeHasher
{
    /// <param name="writeTreeFile">Also write <c>lapis_tree.json</c> in the folder, so verification can say which files changed.</param>
    Task<TreeHashSummary> HashAsync(string root, bool writeTreeFile, CancellationToken cancellationToken = default);
}

/// <summary>What the player has chosen about overlays, as the pipeline and the launcher read it.</summary>
public interface IOverlayPreferences
{
    /// <summary>The <see cref="IOverlayProvider.Key"/> applied to games that need one; null for none.</summary>
    string? DefaultProvider { get; }

    /// <summary>Apply it as soon as a game arrives, when it's safe; otherwise the game stays staged until Configure &amp; Play.</summary>
    bool AutoApply { get; }

    /// <summary>The identity, DLC and controller choices an overlay writes for <paramref name="game"/>.</summary>
    GameRuntimeProfile ProfileFor(GameEntity game);
}

/// <summary>Fixed preferences: tests, and hosts with no settings yet.</summary>
public sealed class StaticOverlayPreferences(string? defaultProvider, bool autoApply = true, GameRuntimeProfile? profile = null) : IOverlayPreferences
{
    public static readonly StaticOverlayPreferences Default = new("lapis-gbe");

    public string? DefaultProvider { get; set; } = defaultProvider;

    public bool AutoApply { get; set; } = autoApply;

    public GameRuntimeProfile Profile { get; set; } = profile ?? new GameRuntimeProfile();

    public GameRuntimeProfile ProfileFor(GameEntity game) => Profile;
}

/// <param name="Blocked">An overlay must not be applied (automatically or by a provider).</param>
/// <param name="Reason">In words the player sees.</param>
public readonly record struct OverlayGuardResult(bool Blocked, string? Reason);

/// <summary>
/// The safety guard in front of every overlay: a game with Denuvo-class DRM or a kernel anti-cheat (Denuvo,
/// EasyAntiCheat, BattlEye and the rest <see cref="ProtectionInfo.BlocksAutomaticOverlay"/> knows) never has an
/// emulator injected automatically, and a provider is never even asked. The decision lives in Core so no
/// provider, driver or plugin can forget it.
/// </summary>
public static class OverlayGuard
{
    public static OverlayGuardResult Check(ProtectionInfo protection)
    {
        if (!protection.BlocksAutomaticOverlay)
            return new OverlayGuardResult(false, null);

        var names = protection.Drm.Concat(protection.AntiCheat).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var what = names.Count > 0 ? string.Join(" and ", names) : protection.Notice ?? "DRM or anti-cheat";

        return new OverlayGuardResult(true, $"{what} would flag or break an emulator; Lapis never applies one to this game.");
    }
}
