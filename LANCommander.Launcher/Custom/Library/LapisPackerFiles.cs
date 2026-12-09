using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LANCommander.Launcher.Custom.Library;

/// <summary>
/// <c>lapis_manifest.json</c>, which LapisPacker writes into a game's install folder: what it found out about
/// the game (Steam AppID, engine, graphics APIs, Steamworks features, executables) and where it keeps saves
/// and config. Mirrors LapisPacker's <c>saves.Manifest</c>. Read field by field, ignoring case, unknown
/// fields and values of the wrong type, so a newer or hand-edited file still shows what it can.
/// </summary>
public sealed class LapisPackerManifest
{
    public const string FileName = "lapis_manifest.json";

    public int Schema { get; init; }
    public string? GeneratedBy { get; init; }
    public DateTimeOffset? GeneratedOn { get; init; }
    public uint? AppId { get; init; }
    public string? Title { get; init; }
    public string? Engine { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> Graphics { get; init; } = [];
    public IReadOnlyList<string> SteamFeatures { get; init; } = [];
    public IReadOnlyList<LapisPackerExecutable> Executables { get; init; } = [];

    /// <summary>Every entry, saves and config (<see cref="LapisPackerFileEntry.Kind"/>).</summary>
    public IReadOnlyList<LapisPackerFileEntry> Saves { get; init; } = [];

    public IEnumerable<LapisPackerFileEntry> SavePaths => Saves.Where(s => !s.IsConfig);

    public IEnumerable<LapisPackerFileEntry> ConfigPaths => Saves.Where(s => s.IsConfig);

    /// <summary>The install folder's manifest; null when there's none or it isn't JSON.</summary>
    public static LapisPackerManifest? TryRead(string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            return null;

        try
        {
            var path = Path.Combine(installDirectory, FileName);

            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Null when <paramref name="json"/> isn't a JSON object.</summary>
    public static LapisPackerManifest? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('﻿'), LapisJson.Options);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var root = document.RootElement;

            return new LapisPackerManifest
            {
                Schema = (int)(LapisJson.Number(root, "schema") ?? 0),
                GeneratedBy = LapisJson.String(root, "generatedBy"),
                GeneratedOn = LapisJson.Date(root, "generatedOn"),
                AppId = LapisJson.Number(root, "appId") is { } appId and > 0 and <= uint.MaxValue ? (uint)appId : null,
                Title = LapisJson.String(root, "title"),
                Engine = LapisJson.String(root, "engine"),
                Platforms = LapisJson.Strings(root, "platforms"),
                Graphics = LapisJson.Strings(root, "graphics"),
                SteamFeatures = LapisJson.Strings(root, "steamFeatures"),
                Executables = LapisJson.Objects(root, "executables").Select(e => new LapisPackerExecutable(
                    LapisJson.String(e, "path") ?? "", LapisJson.String(e, "platform"), LapisJson.String(e, "arch")))
                    .Where(e => e.Path.Length > 0).ToList(),
                Saves = LapisJson.Objects(root, "saves").Select(LapisPackerFileEntry.Read).Where(e => e != null).Cast<LapisPackerFileEntry>().ToList(),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record LapisPackerExecutable(string Path, string? Platform, string? Arch);

/// <summary>One of LapisPacker's save or config entries (its <c>FileEntry</c>).</summary>
public sealed class LapisPackerFileEntry
{
    public string Path { get; init; } = "";
    public string? Pattern { get; init; }
    public string? Regex { get; init; }
    public bool Registry { get; init; }
    public bool Windows { get; init; }
    public bool Linux { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<string> Files { get; init; } = [];
    public string? Note { get; init; }

    /// <summary>"save" or "config"; anything else reads as a save.</summary>
    public string Kind { get; init; } = "save";

    public bool IsConfig => string.Equals(Kind, "config", StringComparison.OrdinalIgnoreCase);

    internal static LapisPackerFileEntry? Read(JsonElement element)
    {
        var path = LapisJson.String(element, "path");

        if (string.IsNullOrWhiteSpace(path))
            return null;

        return new LapisPackerFileEntry
        {
            Path = path,
            Pattern = LapisJson.String(element, "pattern"),
            Regex = LapisJson.String(element, "regex"),
            Registry = LapisJson.Bool(element, "registry") ?? false,
            Windows = LapisJson.Bool(element, "windows") ?? false,
            Linux = LapisJson.Bool(element, "linux") ?? false,
            Sources = LapisJson.Strings(element, "sources"),
            Files = LapisJson.Strings(element, "files"),
            Note = LapisJson.String(element, "note"),
            Kind = LapisJson.String(element, "kind") is { Length: > 0 } kind ? kind.Trim().ToLowerInvariant() : "save",
        };
    }
}

/// <summary>
/// <c>.lapispacker/lapis.json</c> in a game folder LapisPacker pushed: the game's id on each server it was
/// pushed to, keyed by the server URL (lowercased, without a trailing slash). Mirrors <c>lapisapi.State</c>.
/// </summary>
public sealed class LapisPackerState
{
    public const string FolderName = ".lapispacker";
    public const string FileName = "lapis.json";

    /// <summary>Server URL as LapisPacker wrote it → that server's game id.</summary>
    public IReadOnlyDictionary<string, Guid> GameIds { get; init; } = new Dictionary<string, Guid>();

    public static LapisPackerState? TryRead(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return null;

        try
        {
            var path = Path.Combine(folder, FolderName, FileName);

            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    public static LapisPackerState? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('﻿'), LapisJson.Options);

            if (LapisJson.Property(document.RootElement, "servers") is not { ValueKind: JsonValueKind.Object } servers)
                return null;

            var ids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

            foreach (var server in servers.EnumerateObject())
            {
                if (server.Value.ValueKind == JsonValueKind.Object
                    && Guid.TryParse(LapisJson.String(server.Value, "gameId"), out var id) && id != Guid.Empty)
                    ids[NormalizeServer(server.Name)] = id;
            }

            return new LapisPackerState { GameIds = ids };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The game id recorded for <paramref name="server"/> (same scheme, host and port), if any.</summary>
    public Guid? GameIdFor(Uri? server)
    {
        if (server == null)
            return null;

        var wanted = Authority(server.ToString());

        foreach (var (key, id) in GameIds)
        {
            if (wanted != null && Authority(key) == wanted)
                return id;
        }

        return null;
    }

    /// <summary>LapisPacker's key for a server URL: trimmed, lowercased, no trailing slash.</summary>
    public static string NormalizeServer(string url) => url.Trim().TrimEnd('/').ToLowerInvariant();

    private static string? Authority(string url)
        => Uri.TryCreate(NormalizeServer(url), UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : null;
}

/// <summary>Lenient JSON reads for the LapisPacker files.</summary>
internal static class LapisJson
{
    public static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        if (element.TryGetProperty(name, out var exact))
            return exact;

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
    }

    public static string? String(JsonElement element, string name) => Property(element, name) switch
    {
        { ValueKind: JsonValueKind.String } value => value.GetString()?.Trim() is { Length: > 0 } text ? text : null,
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        _ => null,
    };

    public static double? Number(JsonElement element, string name) => Property(element, name) switch
    {
        { ValueKind: JsonValueKind.Number } value when value.TryGetDouble(out var number) => number,
        { ValueKind: JsonValueKind.String } value when double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    public static bool? Bool(JsonElement element, string name) => Property(element, name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.String } value when bool.TryParse(value.GetString(), out var parsed) => parsed,
        _ => null,
    };

    public static DateTimeOffset? Date(JsonElement element, string name)
        => String(element, name) is { } text && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date) && date.Year > 1 ? date : null;

    public static IReadOnlyList<string> Strings(JsonElement element, string name)
        => Property(element, name) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()?.Trim())
                .Where(v => !string.IsNullOrEmpty(v)).Cast<string>().ToList()
            : [];

    public static IEnumerable<JsonElement> Objects(JsonElement element, string name)
        => Property(element, name) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object).ToList()
            : [];
}
