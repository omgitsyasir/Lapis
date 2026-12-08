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
/// <c>[0]</c> and <c>*</c> / <c>[*]</c>; <c>a|b</c> takes the first that has a value. Property names fall back
/// to a case-insensitive match. INI payloads read as an object of sections (keys before any section sit on
/// the root), every value a string. Without record mappings, NDJSON event streams, Goldberg
/// <c>achievements.json</c> and CODEX-style <c>achievements.ini</c> are read as they are.
/// </summary>
/// <example>
/// Goldberg's <c>achievements.json</c> (<c>{ "ACH_WIN": { "earned": true, "earned_time": 1700000000 } }</c>),
/// spelled out as mappings: <c>payload.records = $.*</c>, <c>achievement.apiName = @key</c>,
/// <c>achievement.earned = $.earned</c>, <c>achievement.unlockedAt = $.earned_time</c>.
/// </example>
public static partial class BridgePayloadMapper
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

    /// <summary>
    /// The unlocks in <paramref name="payload"/>. Throws <see cref="FormatException"/> for a payload that can't be read.
    /// With no record mappings (<c>payload.records</c>, <c>achievement.*</c>) the common emulator formats are
    /// recognised as they are: newline-delimited JSON events with a top-level <c>apiName</c> (one per line),
    /// Goldberg / gbe_fork <c>achievements.json</c> (<c>{"ACH": {"earned": true, "earned_time": ...}}</c>) and
    /// CODEX / RUNE / SmartSteamEmu <c>achievements.ini</c> (<c>[ACH]</c> sections with <c>Achieved</c> or
    /// <c>Unlocked</c> and <c>UnlockTime</c>). <paramref name="trace"/>, when given, hears why each record was
    /// taken or skipped.
    /// </summary>
    public static List<BridgeAchievementUnlock> MapAchievementUnlocks(
        string payload,
        IReadOnlyDictionary<string, string> mappings,
        DateTime? now = null,
        Action<string>? trace = null)
    {
        var text = payload.TrimStart('\uFEFF').Trim();
        var format = Mapping(mappings, FormatField, "auto");
        var isJson = IsJson(text, format);
        var fallbackTime = now ?? DateTime.UtcNow;

        if (isJson && SplitJsonLines(text) is { } lines)
        {
            trace?.Invoke($"Newline-delimited JSON: {lines.Count} lines");

            var all = new List<BridgeAchievementUnlock>();

            for (var i = 0; i < lines.Count; i++)
            {
                JsonNode? line;

                try
                {
                    line = ParseJson(lines[i]);
                }
                catch (FormatException ex)
                {
                    trace?.Invoke($"Line {i + 1} skipped: parse error ({ex.InnerException?.Message ?? ex.Message})");
                    continue;
                }

                all.AddRange(MapRoot(line, isIni: false, mappings, fallbackTime, trace));
            }

            return all;
        }

        return MapRoot(Parse(text, format), !isJson, mappings, fallbackTime, trace);
    }

    /// <summary>Which shape <see cref="MapAchievementUnlocks"/> reads a payload as, for diagnostics.</summary>
    public static string DescribeFormat(string payload, IReadOnlyDictionary<string, string> mappings)
    {
        var text = payload.TrimStart('\uFEFF').Trim();
        var format = Mapping(mappings, FormatField, "auto");
        var isJson = IsJson(text, format);

        if (isJson && SplitJsonLines(text) != null)
            return "newline-delimited JSON";

        if (HasRecordMappings(mappings))
            return "custom field mappings";

        try
        {
            return BuiltIn(Parse(text, format), !isJson).Name;
        }
        catch (FormatException)
        {
            return "unreadable";
        }
    }

    private sealed record RecordShape(string Name, string Records, string ApiName, string UnlockedAt, string? Earned);

    private static readonly RecordShape SingleEvent = new("JSON event", "$", "$.apiName", "$.unlockedAt", null);

    private static List<BridgeAchievementUnlock> MapRoot(JsonNode? root, bool isIni, IReadOnlyDictionary<string, string> mappings, DateTime fallbackTime, Action<string>? trace)
    {
        RecordShape shape;

        if (HasRecordMappings(mappings))
        {
            shape = new RecordShape(
                "custom field mappings",
                Mapping(mappings, RecordsField, "$"),
                Mapping(mappings, ApiNameField, "$.apiName"),
                Mapping(mappings, UnlockedAtField, "$.unlockedAt"),
                mappings.TryGetValue(EarnedField, out var earned) && !string.IsNullOrWhiteSpace(earned) ? earned.Trim() : null);
        }
        else
        {
            shape = BuiltIn(root, isIni);
        }

        var unlocks = new List<BridgeAchievementUnlock>();
        var records = Select(new Match(root, null), shape.Records).ToList();

        trace?.Invoke($"Read as {shape.Name}: {records.Count} record{(records.Count == 1 ? "" : "s")}");

        foreach (var record in records)
        {
            // Progress is read by MapAchievementProgress; it never counts as an unlock
            if (record.Node is JsonObject progressMessage && IsProgressMessage(progressMessage))
                continue;

            // Protocol and telemetry messages never unlock, even when a mapping would find a name in them
            // (achievement.cleared carries data.apiName)
            if (record.Node is JsonObject typed && BridgeMessages.GetType(typed) is { } recordType && BridgeMessages.ControlTypes.Contains(recordType))
                continue;

            var apiName = AsString(Field(record, shape.ApiName));

            if (string.IsNullOrWhiteSpace(apiName))
            {
                // Protocol messages (session.start, pong, ...) carry no achievement: not worth a note
                if (record.Node is JsonObject message && BridgeMessages.GetType(message) is { } type)
                {
                    if (!BridgeMessages.ControlTypes.Contains(type))
                        trace?.Invoke($"'{type}' message ignored: it names no achievement");

                    continue;
                }

                trace?.Invoke($"Record {Describe(record)} skipped: missing apiName ({shape.ApiName})");
                continue;
            }

            apiName = apiName.Trim();

            if (shape.Earned != null && !IsTruthy(Field(record, shape.Earned)))
            {
                trace?.Invoke($"{apiName} skipped: not earned");
                continue;
            }

            var time = AsTime(Field(record, shape.UnlockedAt));

            trace?.Invoke($"{apiName} matched, unlocked {(time is { } t ? t.ToString("u") : "now (no time given)")}");
            unlocks.Add(new BridgeAchievementUnlock(apiName, time ?? fallbackTime));
        }

        return unlocks;
    }

    /// <summary>The emulator format a payload is in, when no record mappings say otherwise.</summary>
    private static RecordShape BuiltIn(JsonNode? root, bool isIni)
    {
        if (isIni)
            return new RecordShape("achievements.ini (CODEX / RUNE / SmartSteamEmu)", "$.*", "@key",
                "$.UnlockTime|$.Time|$.UnlockedAt", "$.Achieved|$.Unlocked|$.State");

        switch (root)
        {
            case JsonObject obj when HasProperty(obj, "apiName"):
                return SingleEvent;

            case JsonArray:
                return SingleEvent with { Name = "JSON event list", Records = "$.*" };

            case JsonObject obj when obj.Any(p => p.Value is JsonObject entry && HasProperty(entry, "earned")):
                return new RecordShape("Goldberg achievements.json", "$.*", "@key", "$.earned_time|$.unlockedAt|$.unlock_time", "$.earned");

            default:
                return SingleEvent;
        }
    }

    private static bool HasProperty(JsonObject obj, string name)
        => obj.Any(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase));

    private static bool HasRecordMappings(IReadOnlyDictionary<string, string> mappings)
        => new[] { RecordsField, ApiNameField, UnlockedAtField, EarnedField }
            .Any(field => mappings.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value));

    /// <summary>JSON when the format says so; under <c>auto</c>, when it opens with <c>{</c> or with a <c>[</c> that isn't an INI section header.</summary>
    private static bool IsJson(string text, string format)
    {
        if (format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return true;

        if (format.Equals("ini", StringComparison.OrdinalIgnoreCase))
            return false;

        return text.StartsWith('{') || (text.StartsWith('[') && !IniSectionHeader().IsMatch(text));
    }

    /// <summary>A first line like <c>[ACH_WIN]</c> or <c>[Steam Achievements]</c>, which a JSON array can't be.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\A\[\s*[A-Za-z_][^\]\r\n""]*\][ \t]*(\r?\n|\z)")]
    private static partial System.Text.RegularExpressions.Regex IniSectionHeader();

    /// <summary>
    /// Two or more lines that are each a whole JSON object: an event stream. A pretty-printed document
    /// never qualifies, as its lines don't each open and close an object.
    /// </summary>
    private static List<string>? SplitJsonLines(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        return lines.Count >= 2 && lines.All(l => l.StartsWith('{') && l.EndsWith('}')) ? lines : null;
    }

    private static string Describe(Match record)
    {
        if (record.Key != null)
            return $"'{record.Key}'";

        var json = record.Node?.ToJsonString() ?? "null";

        return json.Length > 80 ? json[..80] + "..." : json;
    }

    /// <summary>Reads JSON or INI into a node.</summary>
    public static JsonNode? Parse(string payload, string format = "auto")
    {
        var text = payload.TrimStart('\uFEFF').Trim();

        return IsJson(text, format) ? ParseJson(text) : ParseIni(text);
    }

    private static JsonNode? ParseJson(string text)
    {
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

    /// <summary>The first value found; <c>a|b</c> tries <c>a</c>, then <c>b</c>.</summary>
    private static object? Field(Match record, string path)
    {
        foreach (var alternative in path.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            object? value = alternative.Equals("@key", StringComparison.OrdinalIgnoreCase)
                ? record.Key
                : Select(record, alternative).Select(m => m.Node).FirstOrDefault();

            if (value != null)
                return value;
        }

        return null;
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
