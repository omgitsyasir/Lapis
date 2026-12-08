using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// The typed messages of the bridge protocol (v2), one JSON object per line on a duplex transport.
/// From the game: <c>session.start</c>, <c>session.end</c>, <c>ping</c>, <c>pong</c>, and achievement
/// events (anything with an <c>apiName</c>; <c>achievement.progress</c> carries progress, not an unlock). From the launcher: <c>state.sync</c> (the achievements already
/// unlocked and progress toward the rest, sent when the game connects and again on <c>session.start</c>), <c>achievement.unlock</c>
/// (Test Unlock while the game runs) and <c>pong</c> (answering <c>ping</c>). Telemetry from the game
/// (<c>presence.update</c>, <c>presence.clear</c>, <c>stat.update</c>, <c>cloud.file</c>) feeds the overlay; commands
/// to it (<c>overlay.state</c>, <c>controller.primary</c>, <c>screenshot.trigger</c>) come from the overlay.
/// </summary>
public static class BridgeMessages
{
    public const int ProtocolVersion = 2;

    public const string SessionStart = "session.start";
    public const string SessionEnd = "session.end";
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string StateSync = "state.sync";
    public const string AchievementUnlock = "achievement.unlock";

    /// <summary>From the game: a Rich Presence key changed, <c>{"type":"presence.update","data":{"key":"status","value":"..."}}</c>.</summary>
    public const string PresenceUpdate = "presence.update";

    /// <summary>From the game: all Rich Presence keys cleared.</summary>
    public const string PresenceClear = "presence.clear";

    /// <summary>From the game: a stat's new value, <c>{"type":"stat.update","data":{"name":"kills","value":12}}</c>.</summary>
    public const string StatUpdate = "stat.update";

    /// <summary>From the game: a cloud (save) file was written or deleted, <c>{"type":"cloud.file","data":{"op":"write","path":"...","bytes":1024}}</c>.</summary>
    public const string CloudFile = "cloud.file";

    /// <summary>To the game: the overlay opened or closed, so the emulator raises <c>GameOverlayActivated_t</c>.</summary>
    public const string OverlayState = "overlay.state";

    /// <summary>To the game: which controller is player one, and whether the others are hidden from it.</summary>
    public const string ControllerPrimary = "controller.primary";

    /// <summary>To the game: take a screenshot the emulator's way.</summary>
    public const string ScreenshotTrigger = "screenshot.trigger";

    /// <summary>From the game: an achievement was cleared (<c>data.apiName</c>, <c>data.unlocked: false</c>). Never an unlock.</summary>
    public const string AchievementCleared = "achievement.cleared";

    /// <summary>From the game: its stats (and maybe achievements, <c>data.achievementsToo</c>) were reset.</summary>
    public const string StatsReset = "stats.reset";

    /// <summary>From the game: the emulator saved a screenshot (<c>data.file</c>, <c>width</c>, <c>height</c>).</summary>
    public const string ScreenshotSaved = "screenshot.saved";

    /// <summary>
    /// From the game: the emulator's queue overflowed and <c>data.count</c> events were lost (<c>session.end</c>'s
    /// <c>data.dropped</c> says the same at the end). Unlocks among them can only be recovered from its files.
    /// </summary>
    public const string BridgeDropped = "bridge.dropped";

    /// <summary>Live session telemetry from the game: never achievements, kept by <see cref="LiveSessionStore"/>.</summary>
    public static readonly IReadOnlySet<string> TelemetryTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        PresenceUpdate, PresenceClear, StatUpdate, CloudFile,
    };

    /// <summary>
    /// From the game: progress toward an achievement,
    /// <c>{"type":"achievement.progress","data":{"apiName":"...","current":12,"max":50}}</c>
    /// (<c>currentProgress</c> / <c>maxProgress</c> also read, at the top level too). Never an unlock by itself.
    /// </summary>
    public const string AchievementProgress = "achievement.progress";

    /// <summary>Message types that carry no achievement; the mapper passes over them without a note.</summary>
    public static readonly IReadOnlySet<string> ControlTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SessionStart, SessionEnd, Ping, Pong, StateSync,
        PresenceUpdate, PresenceClear, StatUpdate, CloudFile,
        // gbe_fork events that name no unlock; achievement.cleared carries an apiName, so it must never be mapped
        AchievementCleared, StatsReset, ScreenshotSaved, BridgeDropped,
        // The launcher's own commands, should a game echo them
        OverlayState, ControllerPrimary, ScreenshotTrigger,
    };

    /// <summary>
    /// <c>{"v":2,"type":"state.sync","unlocked":[...],"progress":{"ACH":{"current":12,"max":50}}}</c>:
    /// what the player has unlocked, and how far along the locked achievements with progress are.
    /// </summary>
    public static string CreateStateSync(IEnumerable<string> unlockedApiNames, IReadOnlyDictionary<string, (int Current, int Max)>? progress = null)
    {
        var unlocked = unlockedApiNames.Distinct(StringComparer.Ordinal).ToList();
        var progressObject = new JsonObject();

        foreach (var (apiName, (current, max)) in (progress ?? new Dictionary<string, (int, int)>()).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(apiName) && !unlocked.Contains(apiName, StringComparer.Ordinal))
                progressObject[apiName] = new JsonObject { ["current"] = current, ["max"] = max };
        }

        return new JsonObject
        {
            ["v"] = ProtocolVersion,
            ["type"] = StateSync,
            ["unlocked"] = new JsonArray(unlocked.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
            ["progress"] = progressObject,
        }.ToJsonString();
    }

    /// <summary><c>{"v":2,"type":"achievement.unlock","apiName":"..."}</c></summary>
    public static string CreateAchievementUnlock(string apiName) => new JsonObject
    {
        ["v"] = ProtocolVersion,
        ["type"] = AchievementUnlock,
        ["apiName"] = apiName,
    }.ToJsonString();

    /// <summary><c>{"v":2,"type":"overlay.state","active":true}</c></summary>
    public static string CreateOverlayState(bool active) => new JsonObject
    {
        ["v"] = ProtocolVersion,
        ["type"] = OverlayState,
        ["active"] = active,
    }.ToJsonString();

    /// <summary><c>{"v":2,"type":"controller.primary","index":0,"isolate":false}</c></summary>
    public static string CreateControllerPrimary(int index, bool isolate) => new JsonObject
    {
        ["v"] = ProtocolVersion,
        ["type"] = ControllerPrimary,
        ["index"] = index,
        ["isolate"] = isolate,
    }.ToJsonString();

    /// <summary><c>{"v":2,"type":"screenshot.trigger"}</c></summary>
    public static string CreateScreenshotTrigger() => new JsonObject { ["v"] = ProtocolVersion, ["type"] = ScreenshotTrigger }.ToJsonString();

    /// <summary><c>{"v":2,"type":"pong"}</c></summary>
    public static string CreatePong() => new JsonObject { ["v"] = ProtocolVersion, ["type"] = Pong }.ToJsonString();

    /// <summary>
    /// The <c>type</c> of a single-line JSON object message that is a control message (see
    /// <see cref="ControlTypes"/>), else null. Cheap: anything not shaped like one is left to the mapper.
    /// </summary>
    public static string? GetControlType(string text)
    {
        var trimmed = text.AsSpan().Trim();

        if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[^1] != '}' || trimmed.IndexOf('\n') >= 0)
            return null;

        try
        {
            if (JsonNode.Parse(trimmed.ToString()) is JsonObject obj && GetType(obj) is { } type && ControlTypes.Contains(type))
                return type.ToLowerInvariant();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>
    /// How many events the emulator says it lost: <c>data.count</c> of <c>bridge.dropped</c>, <c>data.dropped</c> of
    /// <c>session.end</c>; 0 otherwise or when unreadable.
    /// </summary>
    public static long GetDroppedCount(string type, string text)
    {
        var field = type switch
        {
            BridgeDropped => "count",
            SessionEnd => "dropped",
            _ => null,
        };

        if (field == null)
            return 0;

        try
        {
            return JsonNode.Parse(text) is JsonObject { } message
                && message["data"] is JsonObject data
                && data[field] is JsonValue value
                && value.TryGetValue<long>(out var count)
                && count > 0
                    ? count
                    : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    /// <summary>A message object's <c>type</c>, matched ignoring case; null when absent or not a string.</summary>
    public static string? GetType(JsonObject message)
    {
        foreach (var (key, value) in message)
        {
            if (string.Equals(key, "type", StringComparison.OrdinalIgnoreCase)
                && value is JsonValue v && v.TryGetValue<string>(out var type) && !string.IsNullOrWhiteSpace(type))
                return type.Trim();
        }

        return null;
    }
}
