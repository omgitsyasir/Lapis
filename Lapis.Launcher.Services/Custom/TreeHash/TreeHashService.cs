using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Services.Custom.TreeHash;

/// <summary>
/// Hashes a folder by <see cref="LapisTreeSpec"/>: walks it (never following links or junctions, hidden and
/// system files included), BLAKE3s each file, fingerprints executables and Steam API libraries, and reads and
/// writes <c>lapis_tree.json</c>. Don't hash a game while it runs: a file that changes while it's read fails the
/// hash rather than giving a root nobody can reproduce.
/// </summary>
public sealed class TreeHashService(ILogger<TreeHashService>? logger = null)
{
    private const int BufferSize = 1 << 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly EnumerationOptions DirectoryEntries = new()
    {
        RecurseSubdirectories = false,
        // The default skips Hidden and System, which on Linux means every name starting with a dot
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Hashes the folder at <paramref name="root"/>. Throws <see cref="TreeHashException"/> on any error issue.</summary>
    public async Task<LapisTree> ComputeAsync(string root, TreeHashOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new TreeHashOptions();

        var rootDirectory = new DirectoryInfo(Path.GetFullPath(root));

        if (!rootDirectory.Exists)
            throw new DirectoryNotFoundException($"No folder at {rootDirectory.FullName}");

        var exclusions = new TreeExclusions(LapisTreeSpec.EffectiveExclusions(options.Exclude));
        var issues = new ConcurrentBag<TreeHashIssue>();
        var found = Walk(rootDirectory, exclusions, issues, cancellationToken);

        foreach (var group in found.GroupBy(f => f.Path.ToUpperInvariant()).Where(g => g.Count() > 1))
        {
            foreach (var entry in group)
                issues.Add(new TreeHashIssue(TreeHashSeverity.Warning, "case-collision", entry.Path, "differs from another path only in case; Windows can't hold both"));
        }

        var previous = options.ReuseUnchanged
            ? options.Previous?.Entries.Where(e => e.Link == null && e.Modified != null).GroupBy(e => e.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
            : null;

        var entries = new LapisTreeEntry?[found.Count];

        await Parallel.ForEachAsync(
            Enumerable.Range(0, found.Count),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = options.MaxParallelism > 0 ? options.MaxParallelism : Math.Clamp(Environment.ProcessorCount, 1, 4),
                CancellationToken = cancellationToken,
            },
            async (i, token) => entries[i] = await HashEntryAsync(found[i], previous, issues, token));

        var issueList = issues
            .OrderBy(i => i.Severity == TreeHashSeverity.Error ? 0 : 1)
            .ThenBy(i => i.Path, LapisTreeSpec.Utf8Order)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .ToList();

        if (issueList.Any(i => i.Severity == TreeHashSeverity.Error))
            throw new TreeHashException(issueList);

        var tree = new LapisTree
        {
            GeneratedBy = options.GeneratedBy ?? "Lapis",
            GeneratedOn = DateTime.UtcNow,
            Exclude = exclusions.Patterns.ToList(),
            Entries = entries.Select(e => e!).OrderBy(e => e.Path, LapisTreeSpec.Utf8Order).ToList(),
            Issues = issueList.Count == 0 ? null : issueList,
        };

        tree.Root = tree.ComputeRoot();

        _logger.LogDebug("[TreeHash] {Root} is {Hash} ({Count} entries)", rootDirectory.FullName, tree.Root, tree.Entries.Count);

        return tree;
    }

    /// <summary>Reads <c>lapis_tree.json</c> from <paramref name="root"/>; null when there's none or it can't be read.</summary>
    public async Task<LapisTree?> ReadAsync(string root, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(root, LapisTreeSpec.TreeFileName);

        if (!File.Exists(path))
            return null;

        try
        {
            await using var stream = File.OpenRead(path);

            return await JsonSerializer.DeserializeAsync<LapisTree>(stream, JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "[TreeHash] {Path} couldn't be read", path);
            return null;
        }
    }

    /// <summary>Writes <paramref name="tree"/> to <c>lapis_tree.json</c> in <paramref name="root"/>, replacing it whole.</summary>
    public async Task WriteAsync(string root, LapisTree tree, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(root, LapisTreeSpec.TreeFileName);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, tree, JsonOptions, cancellationToken);

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// Rehashes <paramref name="root"/> (no reuse) with the exclusions its <c>lapis_tree.json</c> records, and
    /// compares the result with it.
    /// </summary>
    public async Task<TreeVerification> VerifyAsync(string root, CancellationToken cancellationToken = default)
    {
        var recorded = await ReadAsync(root, cancellationToken);
        var actual = await ComputeAsync(root, new TreeHashOptions { Exclude = recorded?.Exclude ?? [] }, cancellationToken);

        return new TreeVerification(recorded?.Root, actual.Root, Compare(recorded ?? new LapisTree(), actual));
    }

    /// <summary>What changed from <paramref name="before"/> to <paramref name="after"/>, by path.</summary>
    public static TreeDiff Compare(LapisTree before, LapisTree after)
    {
        var old = before.Entries.GroupBy(e => e.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().ToTreeEntry(), StringComparer.Ordinal);
        var now = after.Entries.GroupBy(e => e.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().ToTreeEntry(), StringComparer.Ordinal);

        return new TreeDiff(
            now.Keys.Where(p => !old.ContainsKey(p)).OrderBy(p => p, LapisTreeSpec.Utf8Order).ToList(),
            old.Keys.Where(p => !now.ContainsKey(p)).OrderBy(p => p, LapisTreeSpec.Utf8Order).ToList(),
            now.Where(e => old.TryGetValue(e.Key, out var was) && was != e.Value).Select(e => e.Key).OrderBy(p => p, LapisTreeSpec.Utf8Order).ToList());
    }

    private sealed record Found(string Path, FileSystemInfo Info, string? LinkTarget);

    private static List<Found> Walk(DirectoryInfo root, TreeExclusions exclusions, ConcurrentBag<TreeHashIssue> issues, CancellationToken cancellationToken)
    {
        var found = new List<Found>();
        var pending = new Stack<(DirectoryInfo Directory, string Prefix)>();

        pending.Push((root, ""));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (directory, prefix) = pending.Pop();
            var names = new HashSet<string>(StringComparer.Ordinal);
            List<FileSystemInfo> children;

            try
            {
                children = directory.EnumerateFileSystemInfos("*", DirectoryEntries).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                issues.Add(new TreeHashIssue(TreeHashSeverity.Error, "unreadable", prefix.TrimEnd('/'), $"the folder can't be listed: {ex.Message}"));
                continue;
            }

            foreach (var child in children)
            {
                if (!LapisTreeSpec.TryNormalizeName(child.Name, out var name, out var problem))
                {
                    issues.Add(new TreeHashIssue(TreeHashSeverity.Error, "invalid-name", prefix + child.Name, $"the name {problem}"));
                    continue;
                }

                var path = prefix + name;

                if (!names.Add(name))
                {
                    issues.Add(new TreeHashIssue(TreeHashSeverity.Error, "nfc-collision", path, "two names in the folder are the same once normalized (NFC)"));
                    continue;
                }

                var linkTarget = child.LinkTarget;

                if (linkTarget == null && child is DirectoryInfo subdirectory)
                {
                    if (!exclusions.Matches(path, isDirectory: true))
                    {
                        AddPortabilityIssue(issues, path, name);
                        pending.Push((subdirectory, path + "/"));
                    }

                    continue;
                }

                // Files and links are leaves: directory-only patterns never match a link, even one to a folder
                if (exclusions.Matches(path, isDirectory: false))
                    continue;

                AddPortabilityIssue(issues, path, name);
                found.Add(new Found(path, child, linkTarget));
            }
        }

        return found;
    }

    private static void AddPortabilityIssue(ConcurrentBag<TreeHashIssue> issues, string path, string name)
    {
        if (LapisTreeSpec.WindowsPortabilityProblem(name) is { } problem)
            issues.Add(new TreeHashIssue(TreeHashSeverity.Warning, "not-portable", path, $"the name {problem}"));
    }

    private async Task<LapisTreeEntry?> HashEntryAsync(Found found, Dictionary<string, LapisTreeEntry>? previous, ConcurrentBag<TreeHashIssue> issues, CancellationToken cancellationToken)
    {
        if (found.LinkTarget != null)
        {
            var target = LapisTreeSpec.NormalizeLinkTarget(found.LinkTarget);
            var bytes = Encoding.UTF8.GetBytes(target);

            if (target.StartsWith('/') || Path.IsPathRooted(found.LinkTarget))
                issues.Add(new TreeHashIssue(TreeHashSeverity.Warning, "absolute-link", found.Path, "links to an absolute path, which other machines won't have"));

            return new LapisTreeEntry { Path = found.Path, Size = bytes.Length, Blake3 = Blake3.Hasher.Hash(bytes).ToString(), Link = target };
        }

        var file = (FileInfo)found.Info;
        var fingerprinted = BinaryFingerprint.Applies(file.Name);

        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                file.Refresh();

                var size = file.Length;
                var modified = file.LastWriteTimeUtc;

                if (previous != null
                    && previous.TryGetValue(found.Path, out var known)
                    && known.Size == size
                    && known.Modified is { } knownModified
                    && knownModified.ToUniversalTime() == modified
                    && (!fingerprinted || known.Fingerprint != null))
                {
                    return new LapisTreeEntry { Path = found.Path, Size = size, Blake3 = known.Blake3, Modified = modified, Fingerprint = known.Fingerprint };
                }

                var (hash, length, header) = await HashFileAsync(file.FullName, fingerprinted, cancellationToken);

                file.Refresh();

                if (length == size && file.Length == size && file.LastWriteTimeUtc == modified)
                {
                    return new LapisTreeEntry
                    {
                        Path = found.Path,
                        Size = size,
                        Blake3 = hash,
                        Modified = modified,
                        Fingerprint = fingerprinted ? BinaryFingerprint.Read(file.Name, header) : null,
                    };
                }

                _logger.LogDebug("[TreeHash] {Path} changed while it was read", found.Path);
            }

            issues.Add(new TreeHashIssue(TreeHashSeverity.Error, "changed-while-hashing", found.Path, "the file kept changing while it was read"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new TreeHashIssue(TreeHashSeverity.Error, "unreadable", found.Path, $"the file can't be read: {ex.Message}"));
        }

        return null;
    }

    private static async Task<(string Hash, long Length, byte[] Header)> HashFileAsync(string path, bool keepHeader, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

        try
        {
            await using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
                BufferSize = 0,
            });

            using var hasher = Blake3.Hasher.New();
            var header = keepHeader ? new byte[BinaryFingerprint.HeaderBytes] : [];
            var headerLength = 0;
            long length = 0;
            int read;

            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken)) > 0)
            {
                hasher.Update(buffer.AsSpan(0, read));

                if (headerLength < header.Length)
                {
                    var take = Math.Min(read, header.Length - headerLength);
                    buffer.AsSpan(0, take).CopyTo(header.AsSpan(headerLength));
                    headerLength += take;
                }

                length += read;
            }

            return (hasher.Finalize().ToString(), length, headerLength == header.Length ? header : header[..headerLength]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
