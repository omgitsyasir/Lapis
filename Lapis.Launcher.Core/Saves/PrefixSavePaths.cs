using System.Text.RegularExpressions;

namespace Lapis.Launcher.Core.Saves;

/// <summary>
/// Where Windows' profile variables point inside a Wine/Proton prefix, and the way back. A save path in a
/// manifest is written with <c>%APPDATA%</c>-style variables; on Linux the same path lives under
/// <c>{prefix}/drive_c/users/{user}/...</c> (<c>steamuser</c> under Proton). Translating forwards finds the
/// folder to read; <see cref="Fold"/> turns a prefix path back into the portable variable form, so a save
/// lineage compares the same save across a Windows PC, a Proton prefix and a peer.
/// </summary>
public static partial class PrefixSavePaths
{
    /// <summary>Each variable, under the spellings save paths use (Linux variables are case-sensitive).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Spellings = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["USERPROFILE"] = ["USERPROFILE", "UserProfile", "userprofile"],
        ["APPDATA"] = ["APPDATA", "AppData", "appdata"],
        ["LOCALAPPDATA"] = ["LOCALAPPDATA", "LocalAppData", "localappdata"],
        ["PROGRAMDATA"] = ["PROGRAMDATA", "ProgramData", "programdata"],
        ["PUBLIC"] = ["PUBLIC", "Public", "public"],
    };

    /// <summary>The variables' values for a prefix, by canonical (upper-case) name.</summary>
    public static IReadOnlyDictionary<string, string> Map(string winePrefix, string userName)
    {
        var driveC = Path.Combine(winePrefix, "drive_c");
        var profile = Path.Combine(driveC, "users", userName);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USERPROFILE"] = profile,
            ["APPDATA"] = Path.Combine(profile, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(profile, "AppData", "Local"),
            ["PROGRAMDATA"] = Path.Combine(driveC, "ProgramData"),
            ["PUBLIC"] = Path.Combine(driveC, "users", "Public"),
        };
    }

    /// <summary>
    /// Expands the profile variables of a Windows save path (any case, either slash) into the prefix. Unknown
    /// variables stay.
    /// </summary>
    public static string Translate(string windowsPath, string winePrefix, string userName)
    {
        var map = Map(winePrefix, userName);
        var normalized = windowsPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

        return Variable().Replace(normalized, match =>
            map.TryGetValue(match.Groups["name"].Value.ToUpperInvariant(), out var value) ? value : match.Value);
    }

    /// <summary>
    /// The portable form of a path inside the prefix: the longest profile folder it sits under becomes its
    /// variable (<c>%LOCALAPPDATA%/Game/save.dat</c>), always with <c>/</c>. A path outside the prefix is
    /// returned unchanged (slashes normalized).
    /// </summary>
    public static string Fold(string path, string winePrefix, string userName)
    {
        var full = path.Replace('\\', '/');

        foreach (var (name, folder) in Map(winePrefix, userName).OrderByDescending(e => e.Value.Length))
        {
            var root = folder.Replace('\\', '/').TrimEnd('/');

            if (full.Equals(root, StringComparison.Ordinal))
                return $"%{name}%";

            if (full.StartsWith(root + "/", StringComparison.Ordinal))
                return $"%{name}%/{full[(root.Length + 1)..]}";
        }

        return full;
    }

    [GeneratedRegex("%(?<name>[A-Za-z_]+)%")]
    private static partial Regex Variable();
}
