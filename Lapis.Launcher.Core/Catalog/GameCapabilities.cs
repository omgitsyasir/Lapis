using Lapis.Launcher.Core.Connectivity;

namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// What the player can do with a game here and now. Pages show an action only when its capability is true, so a
/// game with no server never offers a server's actions (Report Issue, cloud status) and a broken install never
/// offers Play.
/// </summary>
public sealed record GameCapabilities
{
    public static readonly GameCapabilities None = new();

    public bool CanPlay { get; init; }
    public bool CanInstall { get; init; }
    public bool CanUninstall { get; init; }
    public bool CanConfigureOverlay { get; init; }
    public bool CanVerifyTreeHash { get; init; }
    public bool CanSyncSaves { get; init; }
    public bool CanShareP2P { get; init; }

    /// <summary>The game's server is the active one: issues can be reported to it.</summary>
    public bool CanReportIssue { get; init; }

    /// <summary>Saves sync with the active server around a launch, so the cloud status pill means something.</summary>
    public bool ShowsServerCloudStatus { get; init; }

    /// <summary>The game is in a server library that can be changed (add/remove).</summary>
    public bool CanManageServerLibrary { get; init; }

    /// <summary>Server-side tools (the Tools tab) can be listed for it.</summary>
    public bool HasServerTools { get; init; }

    /// <summary>
    /// The capabilities of <paramref name="game"/> given what's reachable. Pure: the same inputs always give the
    /// same answer, and nothing here talks to a driver.
    /// </summary>
    public static GameCapabilities For(GameEntity game, CapabilityContext context)
    {
        var server = game.ServerSource(context.Connectivity.ServerKey);
        var serverOnline = server != null && context.Connectivity.ServerOnline;
        var hasFiles = game.State.HasFiles();
        var installedHere = game.Install != null && !string.IsNullOrWhiteSpace(game.Install.Directory);
        // Something here can deliver its files: the active server while it's online, a depot tool or a peer
        var deliverable = serverOnline || game.Sources.Any(s => s.Kind is GameSourceKind.Depot or GameSourceKind.Peer);

        return new GameCapabilities
        {
            CanPlay = game.State == GameState.Installed && installedHere,
            CanInstall = game.State is GameState.Available or GameState.Catalog or GameState.Broken && deliverable,
            CanUninstall = installedHere && game.State is GameState.Installed or GameState.Staged or GameState.Broken,
            CanConfigureOverlay = installedHere && game.State is GameState.Installed or GameState.Staged,
            CanVerifyTreeHash = installedHere && hasFiles,
            CanSyncSaves = installedHere && (server != null || context.LocalSaveBackups),
            CanShareP2P = installedHere && game.State == GameState.Installed && context.P2PAvailable
                          && !string.IsNullOrEmpty(game.Install!.TreeHash),
            CanReportIssue = serverOnline,
            ShowsServerCloudStatus = server != null,
            CanManageServerLibrary = serverOnline,
            HasServerTools = serverOnline,
        };
    }
}

/// <param name="LocalSaveBackups">Saves can be kept in a folder on this computer (Save Backups on).</param>
/// <param name="P2PAvailable">The <c>lapis-p2p</c> sidecar is running.</param>
public sealed record CapabilityContext(ConnectivityState Connectivity, bool LocalSaveBackups = true, bool P2PAvailable = false)
{
    public static readonly CapabilityContext Offline = new(ConnectivityState.Local);
}
