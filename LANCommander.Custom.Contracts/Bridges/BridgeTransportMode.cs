namespace LANCommander.Custom.Contracts.Bridges;

/// <summary>How a running game and the Lapis launcher exchange messages.</summary>
public enum BridgeTransportMode
{
    /// <summary>A named pipe (Windows, or a FIFO elsewhere) named by the profile's endpoint.</summary>
    NamedPipe,

    /// <summary>A Unix domain socket at the profile's endpoint path.</summary>
    UnixSocket,

    /// <summary>A loopback HTTP listener; the endpoint is a port or a <c>http://127.0.0.1:port/path</c> URL.</summary>
    LocalHttp,

    /// <summary>A file the game writes and the launcher watches; the endpoint is its path.</summary>
    FileWatch,
}
