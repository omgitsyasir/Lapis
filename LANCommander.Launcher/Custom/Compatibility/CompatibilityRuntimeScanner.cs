using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>
/// Finds the compatibility runners on a Linux machine: <c>umu-run</c> (<c>/usr/bin</c>, <c>~/.local/bin</c>,
/// <c>PATH</c>), custom Proton builds such as GE-Proton (<c>compatibilitytools.d</c> under each Steam root),
/// Valve's Proton (<c>steamapps/common/Proton*</c> in every Steam library) and the system's <c>wine64</c> /
/// <c>wine</c>. Results come in <see cref="Auto"/> preference order. Pure file-system reads, rooted at the given
/// home and PATH, so tests can point it at a fake tree.
/// </summary>
public sealed partial class CompatibilityRuntimeScanner(string homeDirectory, string? pathVariable, IReadOnlyList<string>? systemBinDirectories = null)
{
    private static readonly string[] DefaultSystemBins = ["/usr/bin", "/usr/local/bin", "/bin", "/opt/wine-stable/bin", "/opt/wine-staging/bin"];

    /// <summary>A scanner for the current user.</summary>
    public static CompatibilityRuntimeScanner ForCurrentUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable("PATH"));

    /// <summary>Steam installs, native and Flatpak, that exist; each once even where they're symlinked together.</summary>
    public IReadOnlyList<string> GetSteamRoots()
    {
        var candidates = new[]
        {
            Path.Combine(homeDirectory, ".local", "share", "Steam"),
            Path.Combine(homeDirectory, ".steam", "root"),
            Path.Combine(homeDirectory, ".steam", "steam"),
            Path.Combine(homeDirectory, ".var", "app", "com.valvesoftware.Steam", "data", "Steam"),
        };

        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var candidate in candidates.Where(Directory.Exists))
        {
            if (seen.Add(Canonical(candidate)))
                roots.Add(candidate);
        }

        return roots;
    }

    /// <summary>The Steam client folder Proton wants in <c>STEAM_COMPAT_CLIENT_INSTALL_PATH</c>; <c>~/.local/share/Steam</c> when there's none.</summary>
    public string GetSteamClientInstallPath()
        => GetSteamRoots().FirstOrDefault() ?? Path.Combine(homeDirectory, ".local", "share", "Steam");

    public IReadOnlyList<CompatibilityRunner> Scan()
    {
        var runners = new List<CompatibilityRunner>();

        if (FindUmu() is { } umu)
            runners.Add(new CompatibilityRunner(CompatibilityRunner.UmuId, "umu-run", CompatibilityRunnerKind.Umu, umu, "System"));

        var steamRoots = GetSteamRoots();

        // GE-Proton and other custom tools, newest first
        runners.AddRange(steamRoots
            .SelectMany(root => ProtonFolders(Path.Combine(root, "compatibilitytools.d"), "*"))
            .Select(folder => ToProton(folder, "Custom"))
            .OrderByDescending(r => r.Name, NaturalComparer.Instance));

        // Valve's: numbered releases newest first, then Experimental and Hotfix
        runners.AddRange(steamRoots
            .SelectMany(GetLibraryFolders)
            .SelectMany(library => ProtonFolders(Path.Combine(library, "steamapps", "common"), "Proton*"))
            .Select(folder => ToProton(folder, "Steam"))
            .OrderBy(r => StartsWithVersion(r.Name) ? 0 : 1)
            .ThenByDescending(r => r.Name, NaturalComparer.Instance));

        foreach (var name in new[] { "wine64", "wine" })
        {
            if (FindOnPath(name) is { } wine)
                runners.Add(new CompatibilityRunner(CompatibilityRunner.WineId(wine), name, CompatibilityRunnerKind.Wine, wine, "System"));
        }

        return runners
            .GroupBy(r => r.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>
    /// The runner Auto uses: umu-run, else the newest custom Proton, else Valve's newest, else Wine. Null when
    /// there's none.
    /// </summary>
    public static CompatibilityRunner? Auto(IReadOnlyList<CompatibilityRunner> runners) => runners.FirstOrDefault();

    private string? FindUmu()
    {
        // /usr/bin (the first system folder), then ~/.local/bin, then PATH and the other system folders
        var system = (systemBinDirectories ?? DefaultSystemBins).Take(1).Select(bin => Path.Combine(bin, "umu-run"));
        var local = Path.Combine(homeDirectory, ".local", "bin", "umu-run");

        foreach (var candidate in system.Append(local))
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return FindOnPath("umu-run");
    }

    private string? FindOnPath(string name)
    {
        var directories = (pathVariable ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(systemBinDirectories ?? DefaultSystemBins);

        foreach (var directory in directories)
        {
            try
            {
                var candidate = Path.Combine(directory, name);

                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry
            }
        }

        return null;
    }

    private static IEnumerable<string> ProtonFolders(string parent, string pattern)
    {
        if (!Directory.Exists(parent))
            return [];

        try
        {
            return Directory.EnumerateDirectories(parent, pattern)
                .Where(folder => File.Exists(Path.Combine(folder, "proton")))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static CompatibilityRunner ToProton(string folder, string source)
    {
        var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var name = ReadDisplayName(folder) ?? folderName;

        return new CompatibilityRunner(CompatibilityRunner.ProtonId(folderName), name, CompatibilityRunnerKind.Proton, Path.Combine(folder, "proton"), source);
    }

    /// <summary>The tool's <c>display_name</c> from <c>compatibilitytool.vdf</c>, else the name in its <c>version</c> file.</summary>
    public static string? ReadDisplayName(string folder)
    {
        try
        {
            var vdf = Path.Combine(folder, "compatibilitytool.vdf");

            if (File.Exists(vdf) && ParseVdfValue(File.ReadAllText(vdf), "display_name") is { Length: > 0 } displayName)
                return displayName;

            var version = Path.Combine(folder, "version");

            if (File.Exists(version) && ParseVersionFile(File.ReadAllText(version)) is { Length: > 0 } versionName)
                return versionName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>The first <c>"key" "value"</c> pair's value in a VDF (KeyValues) text, ignoring case.</summary>
    public static string? ParseVdfValue(string vdf, string key)
    {
        foreach (Match match in VdfPair().Matches(vdf))
        {
            if (string.Equals(match.Groups["key"].Value, key, StringComparison.OrdinalIgnoreCase))
                return Unescape(match.Groups["value"].Value);
        }

        return null;
    }

    /// <summary>Every <c>"path"</c> in Steam's <c>libraryfolders.vdf</c>.</summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdf)
        => VdfPair().Matches(vdf)
            .Where(m => string.Equals(m.Groups["key"].Value, "path", StringComparison.OrdinalIgnoreCase))
            .Select(m => Unescape(m.Groups["value"].Value))
            .Where(p => p.Length > 0)
            .ToList();

    /// <summary>A Proton <c>version</c> file is <c>{build timestamp} {name}</c>; the name, or the whole line without a timestamp.</summary>
    public static string? ParseVersionFile(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

        if (string.IsNullOrEmpty(line))
            return null;

        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return parts.Length == 2 && parts[0].All(char.IsDigit) ? parts[1] : line;
    }

    private IEnumerable<string> GetLibraryFolders(string steamRoot)
    {
        yield return steamRoot;

        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        IReadOnlyList<string> extra = [];

        try
        {
            if (File.Exists(vdf))
                extra = ParseLibraryFolders(File.ReadAllText(vdf));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        foreach (var library in extra)
        {
            if (Directory.Exists(library) && Canonical(library) != Canonical(steamRoot))
                yield return library;
        }
    }

    private static bool StartsWithVersion(string name)
        => name.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase) && name.Length > 7 && char.IsDigit(name[7]);

    private static string Canonical(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);

            return (info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static string Unescape(string value) => value.Replace(@"\\", @"\").Replace("\\\"", "\"");

    [GeneratedRegex("\"(?<key>(?:[^\"\\\\]|\\\\.)*)\"\\s+\"(?<value>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex VdfPair();

    /// <summary>Orders <c>GE-Proton10-2</c> after <c>GE-Proton9-20</c>: runs of digits compare as numbers.</summary>
    public sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return 0;

            if (x == null)
                return -1;

            if (y == null)
                return 1;

            int i = 0, j = 0;

            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    var startI = i;
                    var startJ = j;

                    while (i < x.Length && char.IsDigit(x[i]))
                        i++;

                    while (j < y.Length && char.IsDigit(y[j]))
                        j++;

                    var a = x[startI..i].TrimStart('0');
                    var b = y[startJ..j].TrimStart('0');

                    if (a.Length != b.Length)
                        return a.Length.CompareTo(b.Length);

                    var digits = string.CompareOrdinal(a, b);

                    if (digits != 0)
                        return digits;

                    continue;
                }

                var c = char.ToLowerInvariant(x[i]).CompareTo(char.ToLowerInvariant(y[j]));

                if (c != 0)
                    return c;

                i++;
                j++;
            }

            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
