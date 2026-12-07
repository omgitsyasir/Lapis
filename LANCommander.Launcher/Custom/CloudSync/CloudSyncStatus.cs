namespace LANCommander.Launcher.Custom.CloudSync;

/// <summary>What the CLOUD STATUS block on a game's page shows.</summary>
public enum CloudSyncStatus
{
    /// <summary>No transfer is running and the last one for the game succeeded (or none was needed).</summary>
    UpToDate,

    /// <summary>Saves are being pulled before launch or pushed after exit.</summary>
    Syncing,

    /// <summary>Not connected to the server, so the SDK skips save sync entirely.</summary>
    Offline,

    /// <summary>The last download or upload of the game's saves failed after its retries.</summary>
    Error,
}
