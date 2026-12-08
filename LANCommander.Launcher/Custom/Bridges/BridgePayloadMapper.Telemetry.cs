using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>One piece of live session telemetry a game sent over a v2 bridge.</summary>
public abstract record BridgeTelemetry(DateTime At);

/// <summary><c>presence.update</c>: Rich Presence <see cref="Key"/> is now <see cref="Value"/> (empty or null removes it).</summary>
public sealed record PresenceUpdateTelemetry(string Key, string? Value, DateTime At) : BridgeTelemetry(At);

/// <summary><c>presence.clear</c>: every Rich Presence key is gone.</summary>
public sealed record PresenceClearTelemetry(DateTime At) : BridgeTelemetry(At);

/// <summary><c>stat.update</c>: stat <see cref="Name"/> is now <see cref="Value"/>.</summary>
public sealed record StatUpdateTelemetry(string Name, double Value, DateTime At) : BridgeTelemetry(At);

/// <summary><c>cloud.file</c>: a save file was written (<see cref="Op"/> <c>write</c>) or deleted (<c>delete</c>), and how big it is.</summary>
public sealed record CloudFileTelemetry(string Op, string Path, long? Bytes, DateTime At) : BridgeTelemetry(At);

public static partial class BridgePayloadMapper
{
    /// <summary>
    /// The telemetry in <paramref name="payload"/>: one v2 message object, or lines of them. Fields are read from
    /// <c>data</c>, else the top level: <c>presence.update</c> (<c>key</c>, <c>value</c>), <c>presence.clear</c>,
    /// <c>stat.update</c> (<c>name</c>, <c>value</c>: a number, or a string holding one), <c>cloud.file</c>
    /// (<c>op</c>, <c>path</c>, <c>bytes</c>). Anything else, or a message missing what it needs, is left out.
    /// Never throws.
    /// </summary>
    public static List<BridgeTelemetry> MapTelemetry(string payload, DateTime? now = null)
    {
        var result = new List<BridgeTelemetry>();
        var at = now ?? DateTime.UtcNow;

        foreach (var line in payload.TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length < 2 || line[0] != '{')
                continue;

            JsonObject? message;

            try
            {
                message = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }

            if (message == null || BridgeMessages.GetType(message) is not { } type)
                continue;

            var data = Property(message, "data") as JsonObject ?? message;

            switch (type.ToLowerInvariant())
            {
                case BridgeMessages.PresenceUpdate when Text(data, "key") is { Length: > 0 } key:
                    result.Add(new PresenceUpdateTelemetry(key, Text(data, "value"), at));
                    break;

                case BridgeMessages.PresenceClear:
                    result.Add(new PresenceClearTelemetry(at));
                    break;

                case BridgeMessages.StatUpdate when Text(data, "name") is { Length: > 0 } name && Number(Property(data, "value")) is { } value:
                    result.Add(new StatUpdateTelemetry(name, value, at));
                    break;

                case BridgeMessages.CloudFile when Text(data, "path") is { Length: > 0 } path:
                    var bytes = Number(Property(data, "bytes"));
                    result.Add(new CloudFileTelemetry((Text(data, "op") ?? "write").ToLowerInvariant(), path, bytes is { } b ? (long)b : null, at));
                    break;
            }
        }

        return result;
    }

    /// <summary>A property of <paramref name="obj"/>, its name matched ignoring case.</summary>
    private static JsonNode? Property(JsonObject obj, string name)
    {
        foreach (var (key, value) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        return null;
    }

    /// <summary>A property as text: strings as they are, numbers and booleans as JSON writes them.</summary>
    private static string? Text(JsonObject obj, string name) => Property(obj, name) switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s.Trim(),
        JsonValue v => v.ToJsonString(),
        _ => null,
    };

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;

        if (v.TryGetValue<double>(out var d))
            return double.IsFinite(d) ? d : null;

        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed))
            return parsed;

        if (v.TryGetValue<bool>(out var flag))
            return flag ? 1 : 0;

        return null;
    }
}
