using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// Checks a profile entry's settings against a bridge's schema (the subset <see cref="LANCommander.Custom.Contracts.Bridges.IGameBridge.SettingsSchema"/>
/// describes): required properties, and each known property's type. Unknown properties are allowed, so a
/// newer server can add settings an older launcher ignores.
/// </summary>
public static class BridgeSettingsValidator
{
    public static List<string> Validate(JsonObject schema, JsonObject? settings)
    {
        var errors = new List<string>();
        settings ??= new JsonObject();

        if (schema["required"] is JsonArray required)
        {
            foreach (var name in required.Select(n => n?.GetValue<string>()).Where(n => n != null))
            {
                if (settings[name!] is null)
                    errors.Add($"'{name}' is required.");
            }
        }

        if (schema["properties"] is not JsonObject properties)
            return errors;

        foreach (var (name, definition) in properties)
        {
            if (settings[name] is not { } value || definition?["type"]?.GetValue<string>() is not { } type)
                continue;

            if (!Matches(value, type))
                errors.Add($"'{name}' should be {Article(type)} {type}.");
        }

        return errors;
    }

    /// <summary>A copy of a schema property's settings value as a string map (for <c>fieldMappings</c>-style settings), or null.</summary>
    public static Dictionary<string, string>? ReadStringMap(JsonObject? settings, string name)
    {
        if (settings?[name] is not JsonObject map)
            return null;

        return map
            .Where(p => p.Value is JsonValue)
            .ToDictionary(p => p.Key, p => p.Value!.GetValueKind() == JsonValueKind.String ? p.Value.GetValue<string>() : p.Value.ToJsonString(), System.StringComparer.Ordinal);
    }

    private static bool Matches(JsonNode value, string type) => (type, value.GetValueKind()) switch
    {
        ("string", JsonValueKind.String) => true,
        ("boolean", JsonValueKind.True or JsonValueKind.False) => true,
        ("number", JsonValueKind.Number) => true,
        ("integer", JsonValueKind.Number) => value.AsValue().TryGetValue<long>(out _),
        ("object", JsonValueKind.Object) => true,
        ("array", JsonValueKind.Array) => true,
        _ => false,
    };

    private static string Article(string type) => type is "integer" or "object" or "array" ? "an" : "a";
}
