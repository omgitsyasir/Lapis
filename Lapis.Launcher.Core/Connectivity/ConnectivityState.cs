namespace Lapis.Launcher.Core.Connectivity;

public enum ConnectivityMode
{
    /// <summary>No server configured and no peers: a normal state, shown neutral or not at all.</summary>
    Local,

    /// <summary>No server reachable (or none configured), but paired peers are online.</summary>
    Peers,

    /// <summary>A configured server is reachable and signed in.</summary>
    ServerConnected,

    /// <summary>A configured server is reachable but nobody is signed in.</summary>
    ServerSignedOut,

    /// <summary>A configured server can't be reached (or the player went offline): amber, with Reconnect.</summary>
    ServerOffline,
}

/// <summary>What the launcher can reach right now; drives the status chrome and <see cref="Catalog.GameCapabilities"/>.</summary>
/// <param name="ServerKey">The active server's key (scheme, host and port, lowercase); null with no server.</param>
public sealed record ConnectivityState(ConnectivityMode Mode, string? ServerKey = null, int PeerCount = 0)
{
    public static readonly ConnectivityState Local = new(ConnectivityMode.Local);

    public bool HasServer => ServerKey != null;
    public bool ServerOnline => Mode == ConnectivityMode.ServerConnected;

    /// <summary>
    /// The state from what the launcher knows: a server that's configured, whether it's reachable and signed in,
    /// and how many peers are online. "Offline" is only ever said about a server the player configured.
    /// </summary>
    public static ConnectivityState From(string? serverKey, bool reachable, bool signedIn, int peers = 0)
    {
        if (string.IsNullOrWhiteSpace(serverKey))
            return peers > 0 ? new(ConnectivityMode.Peers, null, peers) : new(ConnectivityMode.Local, null, 0);

        if (!reachable)
            return new(ConnectivityMode.ServerOffline, serverKey, peers);

        return new(signedIn ? ConnectivityMode.ServerConnected : ConnectivityMode.ServerSignedOut, serverKey, peers);
    }

    /// <summary>The status chrome's label.</summary>
    public string Label => Mode switch
    {
        ConnectivityMode.Local => "Local",
        ConnectivityMode.Peers => PeerCount == 1 ? "P2P · 1 peer" : $"P2P · {PeerCount} peers",
        ConnectivityMode.ServerConnected => "Server Connected",
        ConnectivityMode.ServerSignedOut => "Signed Out",
        _ => "Server Offline",
    };
}
