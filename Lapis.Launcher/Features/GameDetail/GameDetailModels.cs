using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Features.GameDetail;

/// <summary>What an action did, in words for the player.</summary>
public sealed record ActionResult(bool Ok, string? Message = null)
{
    public static readonly ActionResult Done = new(true);

    public static ActionResult Failed(string message) => new(false, message);
}

/// <summary>
/// What the game page does for a game. The launcher implements it over its services (a record's launch engine,
/// the transfer manager, the server's install flow, peer sharing); the page only decides what's offered, from
/// <see cref="GameCapabilities"/>.
/// </summary>
public interface IGameActions
{
    /// <summary>Plays the game; a staged one is configured first (Configure &amp; Play).</summary>
    Task<ActionResult> PlayAsync(GameEntity game);

    /// <summary>Gets the game from <paramref name="source"/> (a depot tool, a peer, the server).</summary>
    Task<ActionResult> InstallAsync(GameEntity game, GameSource source);

    /// <summary>Checks the files against the base layer's <c>lapis-tree-v1</c> hash.</summary>
    Task<ActionResult> VerifyAsync(GameEntity game);

    /// <summary>Shares the installed build with paired devices over P2P.</summary>
    Task<ActionResult> ShareAsync(GameEntity game);

    Task<ActionResult> OpenFolderAsync(GameEntity game);

    /// <summary>Opens the issue form for the game's server.</summary>
    Task<ActionResult> ReportIssueAsync(GameEntity game);
}

public enum DetailTab
{
    Overview,
    Achievements,
    Saves,
    Files,
}

/// <summary>One line of the page's <b>Compatibility &amp; Features</b> card: a guide from what's known, never a promise.</summary>
public sealed record CompatibilityRow(string Label, string Value, CompatibilityLevel Level);

public enum CompatibilityLevel
{
    Ready,
    CheckFirst,
    Info,
}

public static class GameCompatibility
{
    /// <summary>The card's rows for <paramref name="game"/>; pure.</summary>
    public static IReadOnlyList<CompatibilityRow> For(GameEntity game, GameCapabilities capabilities)
    {
        var rows = new List<CompatibilityRow>();
        var protection = game.Metadata.Protection;

        if (protection.BlocksAutomaticOverlay)
            rows.Add(new("Overlay", "CHECK FIRST — " + (protection.Notice ?? "protected by " + string.Join(", ", protection.Drm.Concat(protection.AntiCheat))) + ". Use Play without overlay.", CompatibilityLevel.CheckFirst));
        else if (protection.IsKnown)
            rows.Add(new("Protection", "CHECK FIRST — " + (protection.Notice ?? string.Join(", ", protection.Drm.Concat(protection.AntiCheat))), CompatibilityLevel.CheckFirst));
        else
            rows.Add(new("Overlay", "READY", CompatibilityLevel.Ready));

        if (game.Achievements is { Total: > 0 } a)
            rows.Add(new("Achievements", $"{a.Unlocked} / {a.Total}", CompatibilityLevel.Ready));

        if (game.Metadata.MultiplayerModes.Count > 0)
            rows.Add(new("Multiplayer / Co-op", string.Join(", ", game.Metadata.MultiplayerModes.Select(m => m.Type).Distinct()), CompatibilityLevel.Info));
        else if (game.Metadata.Singleplayer)
            rows.Add(new("Players", "Single player", CompatibilityLevel.Info));

        rows.Add(new("Save sync", capabilities.CanSyncSaves ? "READY" : "Not available", capabilities.CanSyncSaves ? CompatibilityLevel.Ready : CompatibilityLevel.Info));

        if (game.Install?.TreeHash != null)
            rows.Add(new("Verified build", "lapis-tree-v1", CompatibilityLevel.Ready));

        if (game.Metadata.Platforms.Count > 0)
            rows.Add(new("Platforms", string.Join(", ", game.Metadata.Platforms), CompatibilityLevel.Info));

        if (!string.IsNullOrWhiteSpace(game.Metadata.Engine))
            rows.Add(new("Engine", game.Metadata.Engine!, CompatibilityLevel.Info));

        return rows;
    }

    /// <summary>The primary action's label and whether it can run, from what the game can do.</summary>
    public static (string Label, bool Enabled) Primary(GameEntity game, GameCapabilities capabilities) => game.State switch
    {
        GameState.Running => ("Running", false),
        GameState.Installed => ("Play", capabilities.CanPlay),
        GameState.Staged => ("Configure & Play", true),
        GameState.Broken => ("Verify Files", capabilities.CanVerifyTreeHash),
        GameState.Queued or GameState.Transferring => ("Downloading…", false),
        _ => capabilities.CanInstall ? ("Get", true) : ("Not available", false),
    };

    /// <summary>The sources the player can get a game from here, the ones that can deliver first.</summary>
    public static IReadOnlyList<GameSource> InstallSources(GameEntity game, bool serverOnline, string? serverKey)
        => game.Sources
            .Where(s => s.Kind switch
            {
                GameSourceKind.Server => serverOnline && string.Equals(s.Scope, serverKey, StringComparison.OrdinalIgnoreCase),
                GameSourceKind.Depot or GameSourceKind.Peer or GameSourceKind.Discover => true,
                _ => false,
            })
            .OrderBy(s => s.Kind == GameSourceKind.Server ? 0 : s.Kind == GameSourceKind.Peer ? 1 : 2)
            .ToList();
}
