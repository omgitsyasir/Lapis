using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>An achievement a game reported as unlocked.</summary>
public sealed record BridgeAchievementUnlock(string ApiName, DateTime UnlockedAt);

/// <summary>
/// Turns a game's payload into Lapis events through a profile's field mappings, so no game's format is
/// written into code. Keys are Lapis fields, values are paths into the payload:
/// <list type="table">
/// <item><term><c>payload.format</c></term><description><c>json</c>, <c>ini</c> or <c>auto</c> (the default: JSON when it starts with <c>{</c> or <c>[</c>).</description></item>
/// <item><term><c>payload.records</c></term><description>Where the records are; default <c>$</c>, the payload is one record. <c>$.*</c> takes every property (or item) of the root.</description></item>
/// <item><term><c>achievement.apiName</c></term><description>The achievement's API name within a record; default <c>$.apiName</c>. <c>@key</c> is the record's own property name.</description></item>
/// <item><term><c>achievement.unlockedAt</c></term><description>Unlock time: Unix seconds or milliseconds, or an ISO 8601 date; default <c>$.unlockedAt</c>. Missing or zero means now.</description></item>
/// <item><term><c>achievement.earned</c></term><description>Optional: a record counts only when this is true, non-zero, <c>"true"</c>, <c>"yes"</c> or <c>"1"</c>.</description></item>
/// </list>
/// Paths: <c>$</c> is the record (or payload, for <c>payload.records</c>), then <c>.name</c>, <c>['name']</c>,
/// <c>[0]</c> and <c>*</c> / <c>[*]</c>. Property names fall back to a case-insensitive match. INI payloads
/// read as an object of sections (keys before any section sit on the root), every value a string.
/// </summary>
/// <example>
/// Goldberg's <c>achievements.json</c> (<c>{ "ACH_WIN": { "earned": true, "earned_time": 1700000000 } }</c>):
/// <c>payload.records = $.*</c>, <c>achievement.apiName = @key</c>, <c>achievement.earned = $.earned</c>,
/// <c>achievement.unlockedAt = $.earned_time</c>.
/// </example>
public static class BridgePayloadMapper
{
    public const string FormatField = "payload.format";
    public const string RecordsField = "payload.records";
    public const string ApiNameField = "achievement.apiName";
    public const string UnlockedAtField = "achievement.unlockedAt";
    public const string EarnedField = "achievement.earned";

    /// <summary>The Lapis fields a profile can map, with what each means; shown in settings.</summary>
    public static readonly IReadOnlyList<(string Field, string Description)> KnownFields =
    [
        (FormatField, "json, ini or auto"),
        (RecordsField, "Where the records are, e.g. $.* (default $)"),
        (ApiNameField, "Achievement API name, e.g. $.id or @key (default $.apiName)"),
        (UnlockedAtField, "Unlock time, Unix or ISO 8601 (default $.unlockedAt)"),
        (EarnedField, "Optional: only records where this is true count"),
    ];

    /// <summary>The unlocks in <paramref name="payload"/>. Throws <see cref="FormatException"/> for a payload that can't be read.</summary>
    public static List<BridgeAchievementUnlock> MapAchievementUnlocks(string payload, IReadOnlyDictionary<string, string> mappings, DateTime? now = null)
    {
        var root = Parse(payload, Mapping(mappings, FormatField, "auto"));
        var recordsPath = Mapping(mappings, RecordsField, "$");
        var apiNamePath = Mapping(mappings, ApiNameField, "$.apiName");
        var unlockedAtPath = Mapping(mappings, UnlockedAtField, "$.unlockedAt");
        var earnedPath = mappings.TryGetValue(EarnedField, out var earned) && !string.IsNullOrWhiteSpace(earned) ? earned.Trim() : null;

        var unlocks = new List<BridgeAchievementUnlock>();
        var fallbackTime = now ?? DateTime.UtcNow;

        foreach (var record in Select(new Match(root, null), recordsPath))
        {
            var apiName = AsString(Field(record, apiNamePath));

            if (string.IsNullOrWhiteSpace(apiName))
                continue;

            if (earnedPath != null && !IsTruthy(Field(record, earnedPath)))
                continue;

            unlocks.Add(new BridgeAchievementUnlock(apiName.Trim(), AsTime(Field(record, unlockedAtPath)) ?? fallbackTime));
        }

        return unlocks;
    }

    /// <summary>Reads JSON or INI into a node.</summary>
    public static JsonNode? Parse(string payload, string format = "auto")
    {
        var text = payload.TrimStart('﻿').Trim();

        var isJson = format.Equals("json", StringComparison.OrdinalIgnoreCase)
            || (!format.Equals("ini", StringComparison.OrdinalIgnoreCase) && (text.StartsWith('{') || text.StartsWith('[')));

        if (!isJson)
            return ParseIni(text);

        try
        {
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new FormatException("The payload isn't valid JSON: " + ex.Message, ex);
        }
    }

    public static JsonObject ParseIni(string text)
    {
        var root = new JsonObject();
        var section = root;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();

            if (line.Length == 0 || line[0] is ';' or '#')
                continue;

            if (line[0] == '[' && line[^1] == ']')
            {
                var name = line[1..^1].Trim();

                if (root[name] is JsonObject existing)
                {
                    section = existing;
                }
                else
                {
                    section = new JsonObject();
                    root[name] = section;
                }

                continue;
            }

            var equals = line.IndexOf('=');

            if (equals <= 0)
                continue;

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();

            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];

            section[key] = value;
        }

        return root;
    }

    private readonly record struct Match(JsonNode? Node, string? Key);

    private static string Mapping(IReadOnlyDictionary<string, string> mappings, string field, string fallback)
        => mappings.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    private static object? Field(Match record, string path)
    {
        if (path.Equals("@key", StringComparison.OrdinalIgnoreCase))
            return record.Key;

        return Select(record, path).Select(m => m.Node).FirstOrDefault();
    }

    /// <summary>Everything <paramref name="path"/> selects from <paramref name="start"/>.</summary>
    private static IEnumerable<Match> Select(Match start, string path)
    {
        var current = new List<Match> { start };

        foreach (var segment in Segments(path))
        {
            var next = new List<Match>();

            foreach (var match in current)
            {
                switch (match.Node)
                {
                    case JsonObject obj when segment == "*":
                        next.AddRange(obj.Select(p => new Match(p.Value, p.Key)));
                        break;

                    case JsonArray array when segment == "*":
                        next.AddRange(array.Select((item, i) => new Match(item, i.ToString(CultureInfo.InvariantCulture))));
                        break;

                    case JsonArray array when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index):
                        if (index < array.Count)
                            next.Add(new Match(array[index], segment));
                        break;

                    case JsonObject obj:
                        if (obj.TryGetPropertyValue(segment, out var value))
                        {
                            next.Add(new Match(value, segment));
                        }
                        else
                        {
                            var loose = obj.FirstOrDefault(p => string.Equals(p.Key, segment, StringComparison.OrdinalIgnoreCase));

                            if (loose.Key != null)
                                next.Add(new Match(loose.Value, loose.Key));
                        }
                        break;
                }
            }

            current = next;
        }

        return current;
    }

    /// <summary>Splits <c>$.a['b c'][0].*</c> into <c>a</c>, <c>b c</c>, <c>0</c>, <c>*</c>.</summary>
    internal static List<string> Segments(string path)
    {
        var segments = new List<string>();
        var text = path.Trim();
        var i = text.StartsWith('$') ? 1 : 0;

        while (i < text.Length)
        {
            var c = text[i];

            if (c == '.')
            {
                i++;
                var start = i;

                while (i < text.Length && text[i] is not '.' and not '[')
                    i++;

                if (i > start)
                    segments.Add(text[start..i]);
            }
            else if (c == '[')
            {
                var close = text.IndexOf(']', i);

                if (close < 0)
                    throw new FormatException($"Unclosed '[' in path '{path}'.");

                segments.Add(text[(i + 1)..close].Trim().Trim('\'', '"'));
                i = close + 1;
            }
            else
            {
                // A bare first segment, as in "a.b"
                var start = i;

                while (i < text.Length && text[i] is not '.' and not '[')
                    i++;

                segments.Add(text[start..i]);
            }
        }

        return segments;
    }

    private static string? AsString(object? value) => value switch
    {
        null => null,
        string s => s,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => null,
    };

    internal static bool IsTruthy(object? value)
    {
        if (value is JsonValue json)
        {
            if (json.TryGetValue<bool>(out var b))
                return b;

            if (json.TryGetValue<double>(out var d))
                return d != 0;
        }

        return AsString(value)?.Trim().ToLowerInvariant() is "true" or "yes" or "1" or "on";
    }

    internal static DateTime? AsTime(object? value)
    {
        double? number = null;

        if (value is JsonValue json && json.TryGetValue<double>(out var d))
            number = d;
        else if (double.TryParse(AsString(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            number = parsed;

        if (number is { } n)
        {
            if (n <= 0)
                return null;

            // Milliseconds since 1970 are past 1e12; seconds won't be for another 30,000 years
            return n > 1e12
                ? DateTime.UnixEpoch.AddMilliseconds(n)
                : DateTime.UnixEpoch.AddSeconds(n);
        }

        if (DateTime.TryParse(AsString(value), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
            return date;

        return null;
    }
}
