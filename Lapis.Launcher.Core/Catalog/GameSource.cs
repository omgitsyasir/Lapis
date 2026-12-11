namespace Lapis.Launcher.Core.Catalog;

public enum GameSourceKind
{
    /// <summary>A folder on this computer the player brought or a tool filled.</summary>
    Local,

    /// <summary>A Lapis (or LANCommander) server's library.</summary>
    Server,

    /// <summary>A depot/acquisition tool the player installed.</summary>
    Depot,

    /// <summary>A paired peer's share.</summary>
    Peer,

    /// <summary>A store catalog (Discover); knows the game, doesn't deliver it.</summary>
    Discover,
}

/// <summary>
/// One place a game comes from. A game with several shows one primary action and the others in a split button.
/// </summary>
/// <param name="DriverKey">The driver that serves it (<c>lapis-server</c>, <c>local</c>, a tool's id...).</param>
/// <param name="Scope">Which instance: a server's key, a device id, a peer id; empty when there's one.</param>
/// <param name="ExternalKey">The source's own id for the game (a server game's GUID, a folder key).</param>
/// <param name="ManifestHash">The tree hash this source offers, when known (matching peers and versions).</param>
public sealed record GameSource(
    GameSourceKind Kind,
    string DriverKey,
    string Scope,
    string ExternalKey,
    string? Label = null,
    string? ManifestHash = null,
    string? Detail = null);
