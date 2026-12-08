using System.Text.Json.Nodes;

namespace LANCommander.Custom.Contracts.Bridges;

/// <summary>
/// One way a running game and Lapis talk, identified by a stable <see cref="Key"/> that Bridge Profiles
/// name. Implementations know nothing about any one title: everything game-specific comes from the
/// profile (endpoint, field mappings, settings). A host runs a profile's bridges for as long as the game
/// runs, and disables one that throws for the rest of that session.
/// </summary>
public interface IGameBridge
{
    /// <summary>Stable key, lowercase words separated by '.' or '-', e.g. <c>transport.named-pipe</c>.</summary>
    string Key { get; }

    /// <summary>One line saying what the bridge does, for settings editors.</summary>
    string Description { get; }

    /// <summary>
    /// The bridge's settings, as a JSON Schema subset: <c>type: object</c>, <c>properties</c> (each with a
    /// <c>type</c> of string, integer, number, boolean or object, and an optional <c>description</c>) and
    /// <c>required</c>. Hosts check a profile entry's settings against it before use.
    /// </summary>
    JsonObject SettingsSchema { get; }

    /// <summary>Starts listening for the game. Must return promptly; the game is waiting to launch.</summary>
    Task<IGameBridgeSession> StartAsync(GameBridgeContext context, CancellationToken cancellationToken);
}

/// <summary>A started bridge. Disposed when the game exits.</summary>
public interface IGameBridgeSession : IAsyncDisposable
{
    /// <summary>Where it listens, with placeholders filled in; shown in logs and settings.</summary>
    string Endpoint { get; }
}

/// <summary>
/// A started bridge that can also write to the game (newline-delimited JSON over a pipe or socket, say).
/// Hosts check for it; a session without it only listens.
/// </summary>
public interface IDuplexGameBridgeSession : IGameBridgeSession
{
    /// <summary>Game processes connected right now.</summary>
    int ConnectedClients { get; }

    /// <summary>Writes one message (a line of JSON, without its newline) to every connected client; returns how many took it.</summary>
    ValueTask<int> SendAsync(string message, CancellationToken cancellationToken = default);
}

/// <summary>One connected game process on a duplex bridge, for replying to it alone.</summary>
public interface IGameBridgeConnection
{
    /// <summary>Unique within the bridge session, for logs.</summary>
    string Id { get; }

    /// <summary>Writes one message (a line of JSON, without its newline); false when the client has gone.</summary>
    ValueTask<bool> SendAsync(string message, CancellationToken cancellationToken = default);
}

/// <summary>What a bridge gets when a game starts.</summary>
public sealed class GameBridgeContext
{
    public required Guid GameId { get; init; }

    public Guid? UserId { get; init; }

    public string? InstallDirectory { get; init; }

    /// <summary>The resolved profile the game runs under.</summary>
    public required BridgeProfileDocument Profile { get; init; }

    /// <summary>This bridge's entry settings (validated), or an empty object.</summary>
    public required JsonObject Settings { get; init; }

    /// <summary>The endpoint this bridge should use: its settings' <c>endpoint</c>, else the profile's, placeholders not yet filled.</summary>
    public string? Endpoint { get; init; }

    /// <summary>Fills <c>{gameId}</c>, <c>{userId}</c>, <c>{pid}</c>, <c>{installDir}</c> and <c>{tempDir}</c>.</summary>
    public required Func<string, string> ResolvePlaceholders { get; init; }

    /// <summary>Hands a payload the game sent to the host, which maps it through the profile's field mappings.</summary>
    public required Func<BridgePayload, ValueTask> OnPayload { get; init; }

    /// <summary>A duplex bridge calls this when a game process connects, so the host can greet it (send it state). Optional.</summary>
    public Func<IGameBridgeConnection, ValueTask>? OnConnected { get; init; }
}

/// <summary>One message from the game, as text (JSON or INI).</summary>
/// <param name="Text">The payload.</param>
/// <param name="IsInitialState">
/// True for state that was already there when the bridge started (a file's first read): the host
/// records what it holds but doesn't announce it as new.
/// </param>
/// <param name="Source">Where it came from, for logs: the file a file watch read, say. Optional.</param>
/// <param name="Connection">On a duplex bridge, the client that sent it, to reply to. Optional.</param>
public sealed record BridgePayload(string Text, bool IsInitialState = false, string? Source = null, IGameBridgeConnection? Connection = null);
