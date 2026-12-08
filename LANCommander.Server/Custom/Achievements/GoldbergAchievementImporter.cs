using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LANCommander.Server.Services;

namespace LANCommander.Server.Custom.Achievements;

/// <summary>
/// Imports an achievement schema from a Goldberg emulator <c>achievements.json</c>
/// (<c>steam_settings/achievements.json</c>, as written by Goldberg's and gbe_fork's config
/// generators): the fallback when a game has no Steam id or no key is set. It reads an uploaded
/// <c>achievements.json</c>, a zip holding one with its images, or the game's latest archive.
/// </summary>
public sealed class GoldbergAchievementImporter(
    IHttpClientFactory httpClientFactory,
    ArchiveService archiveService,
    AchievementSchemaWriter writer,
    ILogger<GoldbergAchievementImporter> logger)
{
    public const string Source = "Goldberg";
    public const string FileName = "achievements.json";
    public const string StatsFileName = "stats.json";
    public const long MaxUploadBytes = 64 * 1024 * 1024;

    /// <summary>Imports an uploaded <c>achievements.json</c>, or a <c>.zip</c> holding one with its icons.</summary>
    public async Task<AchievementImportResult> ImportUploadAsync(Guid gameId, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;

        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);

            return await ImportFromZipAsync(gameId, zip, cancellationToken)
                ?? throw new AchievementImportException($"The zip holds no {FileName}.");
        }

        var result = new AchievementImportResult { Source = Source };
        var parsed = Parse(buffer.ToArray(), result);
        var imported = await ResolveIconsAsync(parsed, _ => null, result, cancellationToken);

        return await writer.WriteAsync(gameId, Source, imported, result, cancellationToken);
    }

    /// <summary>Looks for <c>achievements.json</c> in the game's latest archive and imports it with its icons.</summary>
    public async Task<AchievementImportResult> ImportFromArchiveAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        var archive = await archiveService.GetLatestArchiveAsync(a => a.GameId == gameId)
            ?? throw new AchievementImportException("The game has no archive to look in.");

        var path = await archiveService.GetArchiveFileLocationAsync(archive);

        if (!File.Exists(path))
            throw new AchievementImportException("The game's latest archive file is missing.");

        try
        {
            using var zip = ZipFile.OpenRead(path);

            return await ImportFromZipAsync(gameId, zip, cancellationToken)
                ?? throw new AchievementImportException($"The game's latest archive holds no {FileName} (Goldberg keeps it in steam_settings).");
        }
        catch (InvalidDataException ex)
        {
            throw new AchievementImportException("The game's latest archive isn't a zip.", ex);
        }
    }

    async Task<AchievementImportResult?> ImportFromZipAsync(Guid gameId, ZipArchive zip, CancellationToken cancellationToken)
    {
        // Prefer steam_settings/achievements.json, then the shallowest one
        var entry = zip.Entries
            .Where(e => string.Equals(e.Name, FileName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.FullName.Contains("steam_settings", StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => e.FullName.Count(c => c == '/'))
            .FirstOrDefault();

        if (entry == null)
            return null;

        logger.LogInformation("Importing Goldberg achievements for game {GameId} from {Entry}", gameId, entry.FullName);

        var result = new AchievementImportResult { Source = Source };
        var folder = entry.FullName[..^entry.Name.Length];

        // stats.json beside it gives the maximum of a stat an achievement's progress counts
        var statsEntry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), folder + StatsFileName, StringComparison.OrdinalIgnoreCase));
        var statMaximums = statsEntry != null ? ParseStatMaximums(await ReadAsync(statsEntry, cancellationToken), result) : null;

        var parsed = Parse(await ReadAsync(entry, cancellationToken), result, statMaximums);

        var entries = zip.Entries
            .GroupBy(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var imported = await ResolveIconsAsync(parsed, relative =>
        {
            var normalized = relative.Replace('\\', '/').TrimStart('/');

            return entries.TryGetValue(folder + normalized, out var image) || entries.TryGetValue(normalized, out image)
                ? image
                : null;
        }, result, cancellationToken);

        return await writer.WriteAsync(gameId, Source, imported, result, cancellationToken);
    }

    async Task<IReadOnlyList<ImportedAchievement>> ResolveIconsAsync(
        IReadOnlyList<GoldbergAchievement> parsed,
        Func<string, ZipArchiveEntry?> findEntry,
        AchievementImportResult result,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(SteamAchievementImporter.HttpClientName);
        var imported = new List<ImportedAchievement>(parsed.Count);

        foreach (var a in parsed)
        {
            imported.Add(new ImportedAchievement(
                a.Name,
                a.DisplayName,
                a.Description,
                a.Hidden,
                await LoadIconAsync(a.Icon),
                await LoadIconAsync(a.IconGray),
                // Relative paths are kept too, so a later icon upload can match files by name
                a.Icon,
                a.IconGray,
                a.MaxProgress));
        }

        return imported;

        async Task<byte[]?> LoadIconAsync(string? reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;

            try
            {
                if (IsUrl(reference))
                {
                    var bytes = await client.GetByteArrayAsync(reference, cancellationToken);
                    return bytes.Length <= AchievementIconStore.MaxIconBytes ? bytes : null;
                }

                if (findEntry(reference) is { } entry && entry.Length <= AchievementIconStore.MaxIconBytes)
                    return await ReadAsync(entry, cancellationToken);

                result.Warnings.Add($"Icon {reference} wasn't found; upload a zip with the images to include it.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
            {
                result.Warnings.Add($"Could not read icon {reference}: {ex.Message}");
            }

            return null;
        }
    }

    static bool IsUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    static async Task<byte[]> ReadAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>
    /// Reads Goldberg's format: an array of objects with <c>name</c>, <c>displayName</c> and
    /// <c>description</c> (strings, or objects by language), <c>hidden</c> (0/1, "0"/"1" or a bool),
    /// <c>icon</c> and <c>icon_gray</c> (or <c>icongray</c>), paths relative to the json or URLs. Progress, when
    /// present: <c>maxProgress</c> / <c>max_progress</c>, or gbe_fork's <c>progress</c> object
    /// (<c>{"max_val": "25", "value": {"operand1": "stat_kills"}}</c>), whose stat's maximum comes from
    /// <paramref name="statMaximums"/> (<c>stats.json</c>) when it gives no <c>max_val</c>.
    /// </summary>
    internal static IReadOnlyList<GoldbergAchievement> Parse(byte[] json, AchievementImportResult result, IReadOnlyDictionary<string, int>? statMaximums = null)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(DecodeJson(json), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new AchievementImportException($"The {FileName} isn't valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new AchievementImportException($"The {FileName} should be a JSON array of achievements.");

            var list = new List<GoldbergAchievement>();

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var name = Text(item, "name");

                if (string.IsNullOrWhiteSpace(name))
                {
                    result.Warnings.Add("Skipped an achievement with no name.");
                    continue;
                }

                list.Add(new GoldbergAchievement(
                    name,
                    Text(item, "displayName") ?? name,
                    Text(item, "description"),
                    Flag(item, "hidden"),
                    Text(item, "icon"),
                    Text(item, "icon_gray") ?? Text(item, "icongray"),
                    MaxProgress(item, statMaximums)));
            }

            if (list.Count == 0)
                throw new AchievementImportException($"The {FileName} lists no achievements.");

            return list;
        }
    }

    /// <summary>
    /// The maximum of each stat in a gbe_fork <c>stats.json</c> (an array of <c>{"name", "type", "default"}</c>,
    /// optionally with <c>max</c>, <c>maxValue</c> or <c>max_val</c>), for stats that state one. An unreadable
    /// file is a warning, not a failed import.
    /// </summary>
    internal static IReadOnlyDictionary<string, int> ParseStatMaximums(byte[] json, AchievementImportResult result)
    {
        var maximums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var document = JsonDocument.Parse(DecodeJson(json), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return maximums;

            foreach (var stat in document.RootElement.EnumerateArray())
            {
                if (stat.ValueKind == JsonValueKind.Object && Text(stat, "name") is { Length: > 0 } name
                    && Number(stat, "max", "maxValue", "max_val", "maxvalue") is > 0 and var max)
                    maximums[name] = max;
            }
        }
        catch (JsonException ex)
        {
            result.Warnings.Add($"Ignored {StatsFileName}, which isn't valid JSON: {ex.Message}");
        }

        return maximums;
    }

    static int MaxProgress(JsonElement item, IReadOnlyDictionary<string, int>? statMaximums)
    {
        if (Number(item, "maxProgress", "max_progress") is > 0 and var direct)
            return direct;

        if (!TryGet(item, "progress", out var progress) || progress.ValueKind != JsonValueKind.Object)
            return 0;

        if (Number(progress, "max_val", "maxVal", "max") is > 0 and var max)
            return max;

        // { "value": { "operation": "statvalue", "operand1": "stat_kills" } }: the stat's own maximum
        if (statMaximums != null && TryGet(progress, "value", out var value) && value.ValueKind == JsonValueKind.Object
            && Text(value, "operand1") is { Length: > 0 } stat && statMaximums.TryGetValue(stat, out var statMax))
            return statMax;

        return 0;
    }

    /// <summary>The first of <paramref name="properties"/> holding a whole number (or a string of one); null when none does.</summary>
    static int? Number(JsonElement item, params string[] properties)
    {
        foreach (var property in properties)
        {
            if (!TryGet(item, property, out var value))
                continue;

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && d is >= int.MinValue and <= int.MaxValue)
                return (int)Math.Floor(d);

            if (value.ValueKind == JsonValueKind.String
                && double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= int.MinValue and <= int.MaxValue)
                return (int)Math.Floor(parsed);
        }

        return null;
    }

    /// <summary>
    /// The json as text, with any byte order mark removed: Windows editors and some config generators save
    /// <c>achievements.json</c> with a UTF-8 BOM (EF BB BF), which <see cref="JsonDocument"/> rejects in bytes.
    /// UTF-16/32 files are decoded by their BOM; anything else is read as UTF-8.
    /// </summary>
    internal static string DecodeJson(byte[] json)
    {
        string text;

        using (var reader = new StreamReader(new MemoryStream(json), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
            text = reader.ReadToEnd();

        return text.TrimStart('﻿');
    }

    static string? Text(JsonElement item, string property)
    {
        if (!TryGet(item, property, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            // Localized: { "english": "...", "german": "..." }
            JsonValueKind.Object => value.TryGetProperty("english", out var english) && english.ValueKind == JsonValueKind.String
                ? english.GetString()
                : value.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Value.GetString()).FirstOrDefault(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    static bool Flag(JsonElement item, string property)
    {
        if (!TryGet(item, property, out var value))
            return false;

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.TryGetInt32(out var n) && n != 0,
            JsonValueKind.String => value.GetString() is "1" or "true" or "True",
            _ => false,
        };
    }

    static bool TryGet(JsonElement item, string property, out JsonElement value)
    {
        foreach (var candidate in item.EnumerateObject())
        {
            if (string.Equals(candidate.Name, property, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    internal sealed record GoldbergAchievement(string Name, string DisplayName, string? Description, bool Hidden, string? Icon, string? IconGray, int MaxProgress = 0);
}
