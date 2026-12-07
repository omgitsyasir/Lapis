using System.Text.Json.Nodes;

namespace LANCommander.Custom.Contracts.Bridges;

/// <summary>
/// A Bridge Profile: the declarative, versioned data that says how a game and Lapis talk. Authored
/// on the server, delivered to the launcher, cached there for offline use. A profile with no
/// <see cref="GameId"/> is the server's default, which a game's own profile is merged over.
/// </summary>
public sealed class BridgeProfileDocument
{
    /// <summary>The profile document version this build writes.</summary>
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The game, or null for the server's default profile.</summary>
    public Guid? GameId { get; set; }

    /// <summary>When the profile was last changed, UTC; lets the launcher keep the newer cache.</summary>
    public DateTime UpdatedOn { get; set; }

    public BridgeTransportMode Transport { get; set; } = BridgeTransportMode.NamedPipe;

    /// <summary>
    /// Where the transport listens: a pipe name, socket path, port or URL, or file path. May use
    /// <c>{gameId}</c>, <c>{userId}</c> and <c>{pid}</c>, which the launcher fills in.
    /// </summary>
    public string? EndpointName { get; set; }

    /// <summary>
    /// Maps the game's payload fields to Lapis fields: key is the Lapis field
    /// (e.g. <c>achievement.apiName</c>), value is a path into the game's payload (e.g. <c>$.ach.id</c>).
    /// </summary>
    public Dictionary<string, string> FieldMappings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Environment variables set on the game process at launch. Values may use the same placeholders as <see cref="EndpointName"/>.</summary>
    public Dictionary<string, string> EnvironmentVariables { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The bridges the game uses. Unknown keys are skipped with a warning by the launcher.</summary>
    public List<BridgeProfileEntry> Bridges { get; set; } = [];
}

/// <summary>One bridge a profile turns on, with its settings.</summary>
public sealed class BridgeProfileEntry
{
    /// <summary>The bridge's stable key, e.g. <c>presence.log-tail</c> or <c>achievements.goldberg</c>.</summary>
    public string Bridge { get; set; } = "";

    /// <summary>The bridge's settings, checked against its schema before use.</summary>
    public JsonObject? Settings { get; set; }
}
