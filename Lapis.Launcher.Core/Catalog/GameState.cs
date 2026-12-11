namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// Where a game is in its life on this computer. Exactly one at a time; it changes only through the transfer
/// queue, the post-acquisition pipeline, the library sync and the launch flow.
/// </summary>
public enum GameState
{
    /// <summary>Known (a store page, a peer's share), not owned or offered by any source here.</summary>
    Catalog,

    /// <summary>Some source can deliver it (a server's library, a depot tool, a peer).</summary>
    Available,

    /// <summary>A transfer is waiting to start.</summary>
    Queued,

    /// <summary>Files are being transferred.</summary>
    Transferring,

    /// <summary>Files are present but it needs setup first (no executable chosen, overlay not applied).</summary>
    Staged,

    Installed,

    Running,

    /// <summary>Its folder is gone, its files don't match their hash, or setup failed.</summary>
    Broken,
}

public static class GameStates
{
    /// <summary>Whether the game's files are on this computer.</summary>
    public static bool HasFiles(this GameState state) => state is GameState.Staged or GameState.Installed or GameState.Running;

    /// <summary>Whether a transfer is under way or waiting.</summary>
    public static bool IsTransferring(this GameState state) => state is GameState.Queued or GameState.Transferring;
}
