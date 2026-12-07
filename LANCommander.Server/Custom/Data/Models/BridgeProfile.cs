using LANCommander.Custom.Contracts.Bridges;

namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// A stored Bridge Profile (Lapis-owned table <c>Lapis_BridgeProfiles</c>). The row with no
/// <see cref="GameId"/> is the server's default. Collections are kept as JSON text so every engine
/// stores them the same way; <see cref="BridgeProfileDocument"/> is their shape.
/// </summary>
public class BridgeProfile
{
    public Guid Id { get; set; }

    /// <summary>The upstream game, or null for the default profile.</summary>
    public Guid? GameId { get; set; }

    public int SchemaVersion { get; set; } = BridgeProfileDocument.CurrentSchemaVersion;

    public BridgeTransportMode Transport { get; set; } = BridgeTransportMode.NamedPipe;

    public string? EndpointName { get; set; }

    /// <summary>JSON object: Lapis field to game payload path.</summary>
    public string FieldMappingsJson { get; set; } = "{}";

    /// <summary>JSON object: environment variable name to value.</summary>
    public string EnvironmentVariablesJson { get; set; } = "{}";

    /// <summary>JSON array of <see cref="BridgeProfileEntry"/>.</summary>
    public string BridgesJson { get; set; } = "[]";

    public DateTime CreatedOn { get; set; }

    public DateTime UpdatedOn { get; set; }
}
