using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>Progress toward an achievement a game reported: <see cref="Current"/> of <see cref="Max"/> (0 when the game didn't say).</summary>
public sealed record BridgeAchievementProgress(string ApiName, int Current, int Max, DateTime UpdatedAt);

public static partial class BridgePayloadMapper
{
    /// <summary>
    /// The progress reports in <paramref name="payload"/>, which <see cref="MapAchievementUnlocks"/> never reads
    /// as unlocks. Read: <c>achievement.progress</c> messages (one object, a JSON array of them, or lines of an
    /// NDJSON stream) with the achievement in <c>data</c> or at the top level (<c>apiName</c>,
    /// <c>current</c> / <c>currentProgress</c>, <c>max</c> / <c>maxProgress</c>, optional <c>updatedAt</c>); and,
    /// without record mappings, the progress the emulators keep beside each achievement: Goldberg /
    /// gbe_fork <c>achievements.json</c> (<c>progress</c>, <c>max_progress</c>) and CODEX-style
    /// <c>achievements.ini</c> (<c>CurProgress</c>, <c>MaxProgress</c>). Entries with no maximum are skipped.
    /// Throws <see cref="FormatException"/> for a payload that can't be read.
    /// </summary>
    public static List<BridgeAchievementProgress> MapAchievementProgress(
        string payload,
        IReadOnlyDictionary<string, string> mappings,
        DateTime? now = null,
        Action<string>? trace = null)
    {
        var text = payload.TrimStart('﻿').Trim();
        var format = Mapping(mappings, FormatField, "auto");
        var isJson = IsJson(text, format);
        var fallbackTime = now ?? DateTime.UtcNow;
        var builtIn = !HasRecordMappings(mappings);
        var progress = new List<BridgeAchievementProgress>();

        if (isJson && SplitJsonLines(text) is { } lines)
        {
            foreach (var line in lines)
            {
                JsonNode? node;

                try
                {
                    node = ParseJson(line);
                }
                catch (FormatException)
                {
                    // MapAchievementUnlocks already notes unreadable lines
                    continue;
                }

                progress.AddRange(MapProgressRoot(node, isIni: false, builtIn, fallbackTime));
            }
        }
        else
        {
            progress.AddRange(MapProgressRoot(Parse(text, format), !isJson, builtIn, fallbackTime));
        }

        foreach (var p in progress)
            trace?.Invoke($"{p.ApiName} progress {p.Current}{(p.Max > 0 ? " / " + p.Max : "")}");

        return progress;
    }

    private static IEnumerable<BridgeAchievementProgress> MapProgressRoot(JsonNode? root, bool isIni, bool builtIn, DateTime fallbackTime)
    {
        if (isIni)
        {
            if (!builtIn || root is not JsonObject sections)
                yield break;

            // CODEX / RUNE: [ACH] CurProgress=3 MaxProgress=10
            foreach (var (name, section) in sections)
            {
                if (section is JsonObject values
                    && AsInt(Field(new Match(values, name), "$.MaxProgress|$.Max_Progress")) is > 0 and var max)
                    yield return new BridgeAchievementProgress(name.Trim(), Math.Max(AsInt(Field(new Match(values, name), "$.CurProgress|$.Progress|$.CurrentProgress")) ?? 0, 0), max, fallbackTime);
            }

            yield break;
        }

        switch (root)
        {
            case JsonObject message when IsProgressMessage(message):
                if (ReadProgressMessage(message, fallbackTime) is { } single)
                    yield return single;
                break;

            case JsonArray array:
                foreach (var item in array.OfType<JsonObject>().Where(IsProgressMessage))
                {
                    if (ReadProgressMessage(item, fallbackTime) is { } p)
                        yield return p;
                }
                break;

            // Goldberg / gbe_fork: { "ACH": { "earned": false, "progress": 3, "max_progress": 10 } }
            case JsonObject file when builtIn && file.Any(p => p.Value is JsonObject entry && HasProperty(entry, "earned")):
                foreach (var (name, value) in file)
                {
                    if (value is JsonObject entry
                        && AsInt(Field(new Match(entry, name), "$.max_progress|$.maxProgress")) is > 0 and var max)
                        yield return new BridgeAchievementProgress(name.Trim(), Math.Max(AsInt(Field(new Match(entry, name), "$.progress|$.currentProgress")) ?? 0, 0), max, fallbackTime);
                }
                break;
        }
    }

    /// <summary>A <c>{"type": "achievement.progress"}</c> message.</summary>
    internal static bool IsProgressMessage(JsonObject message)
        => BridgeMessages.GetType(message) is { } type && type.Equals(BridgeMessages.AchievementProgress, StringComparison.OrdinalIgnoreCase);

    private static BridgeAchievementProgress? ReadProgressMessage(JsonObject message, DateTime fallbackTime)
    {
        // The fields sit in "data", or beside "type" in a flat message
        var body = new Match(Field(new Match(message, null), "$.data") as JsonObject ?? message, null);
        var apiName = AsString(Field(body, "$.apiName|$.name|$.id"))?.Trim();

        if (string.IsNullOrWhiteSpace(apiName) || AsInt(Field(body, "$.current|$.currentProgress|$.progress|$.value")) is not { } current)
            return null;

        var max = AsInt(Field(body, "$.max|$.maxProgress|$.max_progress")) ?? 0;
        var at = AsTime(Field(body, "$.updatedAt|$.time|$.timestamp")) ?? fallbackTime;

        return new BridgeAchievementProgress(apiName, Math.Max(current, 0), Math.Max(max, 0), at);
    }

    /// <summary>A whole number from a JSON number or a numeric string (fractions round down); null otherwise.</summary>
    internal static int? AsInt(object? value)
    {
        double? number = null;

        if (value is JsonValue json && json.TryGetValue<double>(out var d))
            number = d;
        else if (double.TryParse(AsString(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            number = parsed;

        return number is { } n && !double.IsNaN(n) ? (int)Math.Clamp(Math.Floor(n), int.MinValue, int.MaxValue) : null;
    }
}
