using System.Security.Cryptography;
using System.Text;
using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Saves;

/// <summary>Records the local save lineage of a game in records.db: which state of its saves came from which, on which device.</summary>
public interface ISaveLineageStore
{
    /// <summary>The newest entry of the game's lineage (any device), if it has one.</summary>
    Task<SaveLineageEntry?> HeadAsync(Guid recordId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SaveLineageEntry>> ListAsync(Guid recordId, int max = 50, CancellationToken cancellationToken = default);

    /// <summary>Adds <paramref name="entry"/> unless the game's head already has its save id. Returns whether it was added.</summary>
    Task<bool> AppendAsync(Guid recordId, SaveLineageEntry entry, string? note = null, CancellationToken cancellationToken = default);
}

/// <summary>What a game's saves look like on disk right now.</summary>
/// <param name="Fingerprint"><c>saves:sha256:{hex}</c> of the save files' portable paths, sizes and modified times (their contents aren't read).</param>
/// <param name="NewestWrite">When a save file last changed, UTC.</param>
public sealed record SaveStateSnapshot(string Fingerprint, DateTime NewestWrite, int FileCount);

/// <summary>Reads the state of a game's saves.</summary>
public interface ISaveStateReader
{
    /// <summary>The state of the saves of <paramref name="game"/> (installed at <paramref name="installDirectory"/>); null when it has no save paths or none exists yet.</summary>
    Task<SaveStateSnapshot?> ReadAsync(GameEntity game, string installDirectory, CancellationToken cancellationToken = default);
}

/// <summary>Where a game's saves are declared (the merged save paths in records.db).</summary>
public interface ISavePathSource
{
    Task<IReadOnlyList<SavePathSpec>> GetAsync(Guid recordId, CancellationToken cancellationToken = default);
}

/// <summary>The Wine/Proton prefix a game runs in on Linux, for translating its Windows save paths.</summary>
public sealed record PrefixTarget(string WinePrefix, string UserName = "steamuser");

public interface IPrefixProvider
{
    /// <summary>The prefix <paramref name="recordId"/> runs in; null when it runs natively (or off Linux).</summary>
    Task<PrefixTarget?> ForAsync(Guid recordId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads a game's save state from its declared save paths: <c>{InstallDir}</c> and Windows profile variables
/// expand against the install folder, the machine, or (on Linux, for a Windows game) its prefix, so the same
/// save is found whether it lives in <c>%APPDATA%</c> on Windows or under <c>drive_c/users/steamuser</c> on Linux. The
/// fingerprint uses the portable (variable) form of each path, so it matches across devices.
/// </summary>
public sealed class SaveStateReader(ISavePathSource paths, IPrefixProvider? prefixes = null) : ISaveStateReader
{
    public async Task<SaveStateSnapshot?> ReadAsync(GameEntity game, string installDirectory, CancellationToken cancellationToken = default)
    {
        var specs = await paths.GetAsync(game.Id, cancellationToken).ConfigureAwait(false);
        var prefix = prefixes == null ? null : await prefixes.ForAsync(game.Id, cancellationToken).ConfigureAwait(false);
        var lines = new List<string>();
        var newest = DateTime.MinValue;

        foreach (var spec in specs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.Equals(spec.Type, "File", StringComparison.OrdinalIgnoreCase) || spec.IsRegex)
                continue;

            var portable = spec.Path.Replace('\\', '/');
            var resolved = Resolve(spec.Path, installDirectory, prefix);

            if (resolved == null)
                continue;

            foreach (var file in FilesOf(resolved))
            {
                try
                {
                    var info = new FileInfo(file);
                    var relative = Path.GetRelativePath(resolved, file).Replace(Path.DirectorySeparatorChar, '/');
                    var modified = info.LastWriteTimeUtc;

                    lines.Add($"{portable}\t{(relative == "." ? "" : relative)}\t{info.Length}\t{modified.Ticks}");
                    newest = modified > newest ? modified : newest;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        if (lines.Count == 0)
            return null;

        lines.Sort(StringComparer.Ordinal);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));

        return new SaveStateSnapshot("saves:sha256:" + Convert.ToHexStringLower(hash), newest, lines.Count);
    }

    /// <summary>The absolute folder or file a save path points at on this machine, or null when it can't be resolved.</summary>
    public static string? Resolve(string path, string installDirectory, PrefixTarget? prefix)
    {
        var expanded = path.Replace("{InstallDir}", installDirectory, StringComparison.OrdinalIgnoreCase);

        expanded = prefix != null
            ? PrefixSavePaths.Translate(expanded, prefix.WinePrefix, prefix.UserName)
            : OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(expanded) : ExpandUnix(expanded);

        expanded = expanded.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

        if (expanded.Contains('%'))
            return null; // An unknown variable: nowhere to look

        return Path.IsPathRooted(expanded) ? expanded : Path.GetFullPath(Path.Combine(installDirectory, expanded));
    }

    private static string ExpandUnix(string path)
        => System.Text.RegularExpressions.Regex.Replace(path, "%(?<n>[A-Za-z_]+)%", m => Environment.GetEnvironmentVariable(m.Groups["n"].Value) ?? m.Value);

    private static IEnumerable<string> FilesOf(string path)
    {
        if (File.Exists(path))
            return [path];

        if (!Directory.Exists(path))
            return [];

        try
        {
            return Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
