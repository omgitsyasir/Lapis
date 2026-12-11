using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Core.Overlays;

/// <summary>Hashes a file's bytes with BLAKE3 (Core has no hashing package: Services provides it).</summary>
public interface IFileHasher
{
    /// <returns>The BLAKE3 hex of the file and its length.</returns>
    Task<(string Blake3, long Size)> HashFileAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>One file an overlay owns.</summary>
/// <param name="Path">Relative to the game folder, <c>/</c>-separated.</param>
/// <param name="Replaced">It took the place of a base file, whose original is kept in <c>.lapis-vanilla/files/{Path}</c>.</param>
/// <param name="OriginalSize">Of the base file it replaced.</param>
/// <param name="OriginalBlake3">Of the base file it replaced: what the base's tree hash counts.</param>
public sealed record OverlayFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("replaced")] bool Replaced,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("blake3")] string Blake3,
    [property: JsonPropertyName("originalSize")] long? OriginalSize = null,
    [property: JsonPropertyName("originalBlake3")] string? OriginalBlake3 = null);

/// <summary>
/// An overlay layer on disk: the files a provider put over a game's hashed base, kept at
/// <c>.lapis-vanilla/overlay-{provider}.json</c>. <c>.lapis-vanilla/</c> is excluded from every tree, so the
/// record and the originals never change the base's hash; and with this list the base's hash can be rebuilt from
/// a folder that has an overlay on it (the replaced files count as their originals, the added ones not at all),
/// which is what lets two peers with different overlays share one base.
/// </summary>
public sealed record OverlayManifest
{
    public const int CurrentSchema = 1;

    [JsonPropertyName("schema")]
    public int Schema { get; init; } = CurrentSchema;

    [JsonPropertyName("provider")]
    public string Provider { get; init; } = "";

    [JsonPropertyName("version")]
    public string? Version { get; init; }

    [JsonPropertyName("appliedOn")]
    public DateTime AppliedOn { get; init; }

    [JsonPropertyName("files")]
    public IReadOnlyList<OverlayFile> Files { get; init; } = [];

    /// <summary>The overlay's identity alone: a hash of its files' paths and contents, never the base's.</summary>
    [JsonIgnore]
    public string TreeHash
    {
        get
        {
            var lines = Files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => $"{f.Path}\t{f.Size}\t{f.Blake3}");
            var bytes = Encoding.UTF8.GetBytes("lapis-overlay-v1\n" + string.Join('\n', lines) + "\n");

            return "overlay:sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        }
    }

    [JsonIgnore]
    public IReadOnlyList<OverlayFile> Replaced => Files.Where(f => f.Replaced).ToList();

    [JsonIgnore]
    public IReadOnlyList<OverlayFile> Added => Files.Where(f => !f.Replaced).ToList();
}

/// <summary>What to put in the game folder: either bytes or a file to copy.</summary>
public sealed record OverlayFileSource(string RelativePath, byte[]? Content = null, string? SourcePath = null)
{
    public static OverlayFileSource FromText(string relativePath, string text) => new(relativePath, Encoding.UTF8.GetBytes(text));

    public static OverlayFileSource FromFile(string relativePath, string sourcePath) => new(relativePath, null, sourcePath);
}

public sealed class OverlayException(string message) : Exception(message);

/// <summary>
/// Puts an overlay over a game folder and takes it off again, without ever touching the base's identity: each
/// file it replaces is first kept whole under <c>.lapis-vanilla/files/</c>, and the manifest says which files
/// are the overlay's. Applying again (a new player name, another emulator version) keeps the first originals.
/// One overlay owns a path: a second provider asking for the same file is refused rather than backing up the
/// first one's file as if it were the game's.
/// </summary>
public sealed class OverlayLayerWriter(IFileHasher hasher, TimeProvider? time = null)
{
    public const string VanillaFolder = ".lapis-vanilla";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static string ManifestPath(string root, string provider) => Path.Combine(root, VanillaFolder, $"overlay-{SafeName(provider)}.json");

    private static string OriginalPath(string root, string relative) => Path.Combine(root, VanillaFolder, "files", relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The manifest <paramref name="provider"/> left in <paramref name="root"/>; null when there's none or it can't be read.</summary>
    public static OverlayManifest? Read(string root, string provider)
    {
        var path = ManifestPath(root, provider);

        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<OverlayManifest>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Every overlay's manifest in <paramref name="root"/>.</summary>
    public static IReadOnlyList<OverlayManifest> ReadAll(string root)
    {
        var folder = Path.Combine(root, VanillaFolder);

        if (!Directory.Exists(folder))
            return [];

        var manifests = new List<OverlayManifest>();

        foreach (var file in Directory.EnumerateFiles(folder, "overlay-*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                if (JsonSerializer.Deserialize<OverlayManifest>(File.ReadAllText(file), Json) is { } manifest)
                    manifests.Add(manifest);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
            }
        }

        return manifests;
    }

    /// <summary>
    /// Writes <paramref name="files"/> into <paramref name="root"/> as <paramref name="provider"/>'s overlay,
    /// keeping the originals of the files it replaces. Throws <see cref="OverlayException"/> (before changing
    /// anything) for a path that leaves the folder, is another overlay's, or a source that isn't there.
    /// </summary>
    public async Task<OverlayManifest> ApplyAsync(string root, string provider, string? version, IReadOnlyList<OverlayFileSource> files, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);

        if (!Directory.Exists(root))
            throw new OverlayException($"{root} isn't a folder.");

        var previous = Read(root, provider);
        var others = ReadAll(root).Where(m => !string.Equals(m.Provider, provider, StringComparison.Ordinal)).SelectMany(m => m.Files.Select(f => (m.Provider, f.Path))).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var relative = Validate(root, file.RelativePath);

            if (!seen.Add(relative))
                throw new OverlayException($"{relative} is listed twice.");

            if (others.FirstOrDefault(o => string.Equals(o.Path, relative, StringComparison.OrdinalIgnoreCase)) is { Provider: { } owner } && owner.Length > 0)
                throw new OverlayException($"{relative} belongs to the {owner} overlay.");

            if (file.Content == null && (file.SourcePath == null || !File.Exists(file.SourcePath)))
                throw new OverlayException($"The overlay file for {relative} is missing ({file.SourcePath ?? "no source"}).");
        }

        var result = new List<OverlayFile>();

        foreach (var source in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = source.RelativePath.Replace('\\', '/');
            var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            var before = previous?.Files.FirstOrDefault(f => string.Equals(f.Path, relative, StringComparison.Ordinal));
            long? originalSize = before?.OriginalSize;
            var originalHash = before?.OriginalBlake3;
            var replaced = before?.Replaced ?? false;

            if (before == null && File.Exists(target))
            {
                // The game's own file: keep it whole before anything is written over it
                var keep = OriginalPath(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                File.Copy(target, keep, overwrite: true);
                (originalHash, var size) = await hasher.HashFileAsync(keep, cancellationToken);
                originalSize = size;
                replaced = true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await WriteAsync(target, source, cancellationToken);

            var (hash, length) = await hasher.HashFileAsync(target, cancellationToken);
            result.Add(new OverlayFile(relative, replaced, length, hash, originalSize, originalHash));
        }

        // Files an earlier apply wrote that this one doesn't: put back what was there
        foreach (var gone in previous?.Files.Where(p => !result.Any(r => string.Equals(r.Path, p.Path, StringComparison.Ordinal))) ?? [])
            Restore(root, gone);

        var manifest = new OverlayManifest
        {
            Provider = provider,
            Version = version,
            AppliedOn = _time.GetUtcNow().UtcDateTime,
            Files = result.OrderBy(f => f.Path, StringComparer.Ordinal).ToList(),
        };

        Directory.CreateDirectory(Path.Combine(root, VanillaFolder));
        await File.WriteAllTextAsync(ManifestPath(root, provider), JsonSerializer.Serialize(manifest, Json), cancellationToken);

        return manifest;
    }

    /// <summary>Takes <paramref name="provider"/>'s overlay off: originals back, its own files deleted. Returns how many files it touched.</summary>
    public int Remove(string root, string provider)
    {
        root = Path.GetFullPath(root);

        if (Read(root, provider) is not { } manifest)
            return 0;

        var touched = 0;

        foreach (var file in manifest.Files)
        {
            if (Restore(root, file))
                touched++;
        }

        File.Delete(ManifestPath(root, provider));
        PruneEmpty(Path.Combine(root, VanillaFolder, "files"));
        PruneEmpty(Path.Combine(root, VanillaFolder));

        return touched;
    }

    /// <summary>Which of the overlay's files are no longer as it left them.</summary>
    public async Task<OverlayDrift> CheckAsync(string root, OverlayManifest manifest, CancellationToken cancellationToken = default)
    {
        var missing = new List<string>();
        var changed = new List<string>();

        foreach (var file in manifest.Files)
        {
            var path = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(path))
            {
                missing.Add(file.Path);
                continue;
            }

            var (hash, _) = await hasher.HashFileAsync(path, cancellationToken);

            if (!string.Equals(hash, file.Blake3, StringComparison.OrdinalIgnoreCase))
                changed.Add(file.Path);
        }

        return new OverlayDrift(missing, changed);
    }

    private static bool Restore(string root, OverlayFile file)
    {
        var target = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
        var original = OriginalPath(root, file.Path);

        try
        {
            if (file.Replaced)
            {
                if (!File.Exists(original))
                    return false; // Nothing to put back: leave what's there rather than delete the game's file

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(original, target, overwrite: true);
                File.Delete(original);
                return true;
            }

            if (!File.Exists(target))
                return false;

            File.Delete(target);
            PruneEmpty(Path.GetDirectoryName(target)!, stopAt: root);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task WriteAsync(string target, OverlayFileSource source, CancellationToken cancellationToken)
    {
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";

        try
        {
            if (source.Content != null)
                await File.WriteAllBytesAsync(temporary, source.Content, cancellationToken);
            else
                File.Copy(source.SourcePath!, temporary, overwrite: true);

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static string Validate(string root, string relative)
    {
        var normalized = relative.Replace('\\', '/');

        if (string.IsNullOrWhiteSpace(normalized) || Path.IsPathRooted(normalized) || normalized.StartsWith('/')
            || normalized.Split('/').Any(part => part is ".." or "." or ""))
            throw new OverlayException($"'{relative}' isn't a path inside the game folder.");

        if (normalized.StartsWith(VanillaFolder + "/", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith(".lancommander/", StringComparison.OrdinalIgnoreCase))
            throw new OverlayException($"'{relative}' is in a folder Lapis keeps for itself.");

        var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));

        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new OverlayException($"'{relative}' leaves the game folder.");

        return normalized;
    }

    private static void PruneEmpty(string folder, string? stopAt = null)
    {
        try
        {
            while (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()
                   && (stopAt == null || !string.Equals(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)))
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder)!;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string SafeName(string provider) => new(provider.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
}

/// <summary>What changed in an overlay's files since it was applied.</summary>
public sealed record OverlayDrift(IReadOnlyList<string> Missing, IReadOnlyList<string> Changed)
{
    public bool IsIntact => Missing.Count == 0 && Changed.Count == 0;
}
