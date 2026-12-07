using System.Text.Json;
using LANCommander.Custom.Contracts.Bridges;

namespace LANCommander.Server.Custom.Bridges;

/// <summary>The text forms the bridge profile editors use: <c>name=value</c> lines and a JSON bridges array.</summary>
public static class BridgeProfileText
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string FormatPairs(IEnumerable<KeyValuePair<string, string>> pairs) =>
        string.Join('\n', pairs.Select(p => $"{p.Key}={p.Value}"));

    /// <summary>One <c>name=value</c> per line; blank lines ignored, the first <c>=</c> splits.</summary>
    public static Dictionary<string, string> ParsePairs(string? text, string what, List<string> errors)
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');

            if (separator <= 0)
            {
                errors.Add($"The {what} '{line}' needs the form name=value.");
                continue;
            }

            pairs[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        return pairs;
    }

    public static string FormatBridges(IEnumerable<BridgeProfileEntry> bridges) => JsonSerializer.Serialize(bridges, Json);

    public static List<BridgeProfileEntry> ParseBridges(string? text, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<BridgeProfileEntry>>(text, Json) ?? [];
        }
        catch (JsonException ex)
        {
            errors.Add($"Bridges isn't a valid JSON array: {ex.Message}");
            return [];
        }
    }

    public static string FormatDocument(BridgeProfileDocument document) => JsonSerializer.Serialize(document, Json);
}
