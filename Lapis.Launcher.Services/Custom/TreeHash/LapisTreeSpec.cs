using System.Globalization;
using System.Text;

namespace Lapis.Launcher.Services.Custom.TreeHash;

/// <summary>A file, or a symbolic link (or junction), in a tree.</summary>
public enum TreeEntryKind
{
    File,
    Link,
}

/// <summary>
/// One entry of a tree as the root hash sees it. For a file, <see cref="Size"/> and <see cref="Blake3"/> are its
/// length and the BLAKE3 of its bytes; for a link, the UTF-8 length and BLAKE3 of its normalized target.
/// </summary>
public readonly record struct TreeEntry(string Path, TreeEntryKind Kind, long Size, string Blake3);

/// <summary>
/// The <c>lapis-tree-v1</c> format: how a folder's files become one deterministic root hash,
/// <c>tree:blake3:{64 lowercase hex}</c>, identical on Windows and Linux and in LapisPacker (Go,
/// <c>lukechampine.com/blake3</c>). Everything here is the spec; <c>Custom/TreeHash/README.md</c> describes it
/// in prose and the test vectors in <c>Lapis.Launcher.Services.Tests/Custom/TreeHash/vectors/</c> pin it.
/// </summary>
/// <remarks>
/// The root is the BLAKE3 of these UTF-8 lines, each ending in <c>\n</c>:
/// <code>
/// lapis-tree-v1
/// x\t{pattern}                      one per exclusion pattern (normalized, distinct, sorted)
/// f\t{size}\t{blake3 hex}\t{path}     one per file
/// l\t{size}\t{blake3 hex}\t{path}     one per link
/// </code>
/// Patterns and entries are sorted by the ordinal order of their UTF-8 bytes (not UTF-16 code units, which put
/// characters above U+FFFF before U+E000–U+FFFF). <c>lapis_tree.json</c> is never hashed: it only records the
/// entries, and JSON encoders differ between languages.
/// </remarks>
public static class LapisTreeSpec
{
    public const string Version = "lapis-tree-v1";
    public const string RootPrefix = "tree:blake3:";
    public const string TreeFileName = "lapis_tree.json";

    /// <summary>Excluded from every tree, before any pattern a caller adds.</summary>
    public static readonly IReadOnlyList<string> BuiltInExclusions =
    [
        TreeFileName,
        ".lapis-vanilla/",
        ".lancommander/",
        ".lapispacker/",
        "lapis_manifest.json",
    ];

    /// <summary>Orders strings by their UTF-8 bytes.</summary>
    public static readonly IComparer<string> Utf8Order = Comparer<string>.Create(CompareUtf8);

    public static int CompareUtf8(string? a, string? b)
    {
        if (ReferenceEquals(a, b))
            return 0;

        if (a == null)
            return -1;

        if (b == null)
            return 1;

        // Equal UTF-16 prefixes are equal UTF-8 prefixes; compare from the first difference, by code point,
        // which orders exactly as UTF-8 bytes do
        var i = 0;

        while (i < a.Length && i < b.Length && a[i] == b[i])
            i++;

        if (i == a.Length || i == b.Length)
            return a.Length.CompareTo(b.Length);

        // Back up to the start of a surrogate pair split by the difference
        if (i > 0 && char.IsHighSurrogate(a[i - 1]))
            i--;

        var ra = Rune.GetRuneAt(a, i).Value;
        var rb = Rune.GetRuneAt(b, i).Value;

        return ra.CompareTo(rb);
    }

    /// <summary>The root hash of <paramref name="entries"/> excluded by <paramref name="exclusions"/> (already effective).</summary>
    public static string ComputeRoot(IEnumerable<TreeEntry> entries, IEnumerable<string> exclusions)
    {
        var bytes = EncodeCanonical(entries, exclusions);

        return RootPrefix + Blake3.Hasher.Hash(bytes).ToString();
    }

    /// <summary>The canonical bytes <see cref="ComputeRoot"/> hashes.</summary>
    public static byte[] EncodeCanonical(IEnumerable<TreeEntry> entries, IEnumerable<string> exclusions)
    {
        var builder = new StringBuilder();

        builder.Append(Version).Append('\n');

        foreach (var pattern in NormalizePatterns(exclusions))
            builder.Append("x\t").Append(pattern).Append('\n');

        string? previous = null;

        foreach (var entry in entries.OrderBy(e => e.Path, Utf8Order))
        {
            if (previous != null && CompareUtf8(previous, entry.Path) == 0)
                throw new ArgumentException($"Two entries have the path '{entry.Path}'", nameof(entries));

            if (entry.Blake3.Length != 64 || !entry.Blake3.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                throw new ArgumentException($"'{entry.Path}' doesn't have a lowercase hex BLAKE3 hash", nameof(entries));

            builder.Append(entry.Kind == TreeEntryKind.Link ? 'l' : 'f').Append('\t')
                .Append(entry.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.Blake3).Append('\t')
                .Append(entry.Path).Append('\n');

            previous = entry.Path;
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>The built-in exclusions plus <paramref name="extra"/>, normalized, distinct and sorted.</summary>
    public static IReadOnlyList<string> EffectiveExclusions(IEnumerable<string>? extra)
        => NormalizePatterns(BuiltInExclusions.Concat(extra ?? []));

    public static IReadOnlyList<string> NormalizePatterns(IEnumerable<string> patterns)
        => patterns
            .Select(NormalizePattern)
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, Utf8Order)
            .ToList();

    /// <summary>
    /// A pattern as the spec writes it: <c>\</c> becomes <c>/</c>, no leading <c>/</c> or <c>./</c>, no repeated
    /// <c>/</c>, NFC, ASCII letters lowercased (patterns match ASCII case-insensitively). A trailing <c>/</c>
    /// (directories only) is kept. Empty when nothing is left.
    /// </summary>
    public static string NormalizePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return "";

        var value = pattern.Trim().Replace('\\', '/');

        while (value.Contains("//", StringComparison.Ordinal))
            value = value.Replace("//", "/", StringComparison.Ordinal);

        while (value.StartsWith("./", StringComparison.Ordinal))
            value = value[2..];

        value = value.TrimStart('/');

        if (value is "" or "/")
            return "";

        return AsciiLower(value.Normalize(NormalizationForm.FormC));
    }

    /// <summary>
    /// A directory entry's name as the spec writes it (NFC), or why it can't be: names with control characters
    /// (U+0000–U+001F, U+007F), U+FFFD (what .NET makes of bytes that aren't UTF-8), unpaired surrogates, or
    /// <c>.</c>/<c>..</c> can't be hashed the same everywhere.
    /// </summary>
    public static bool TryNormalizeName(string name, out string normalized, out string? problem)
    {
        normalized = "";
        problem = null;

        if (name is "" or "." or "..")
        {
            problem = "not a file name";
            return false;
        }

        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];

            if (c < 0x20 || c == 0x7F)
            {
                problem = "contains a control character";
                return false;
            }

            if (c == '�')
            {
                problem = "isn't valid UTF-8 (or contains U+FFFD)";
                return false;
            }

            if (char.IsHighSurrogate(c) && (i + 1 >= name.Length || !char.IsLowSurrogate(name[i + 1])))
            {
                problem = "contains an unpaired surrogate";
                return false;
            }

            if (char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(name[i - 1])))
            {
                problem = "contains an unpaired surrogate";
                return false;
            }
        }

        normalized = name.Normalize(NormalizationForm.FormC);
        return true;
    }

    /// <summary>Why a valid name wouldn't survive on Windows, or null.</summary>
    public static string? WindowsPortabilityProblem(string name)
    {
        if (name.EndsWith('.') || name.EndsWith(' '))
            return "ends in a dot or space";

        if (name.IndexOfAny(['<', '>', ':', '"', '|', '?', '*', '\\']) >= 0)
            return "contains a character Windows doesn't allow";

        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();

        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9'))
            return "is a reserved name on Windows";

        return null;
    }

    /// <summary>A link target as the spec writes it: <c>\</c> becomes <c>/</c>, NFC.</summary>
    public static string NormalizeLinkTarget(string target) => target.Replace('\\', '/').Normalize(NormalizationForm.FormC);

    internal static string AsciiLower(string value)
    {
        Span<char> buffer = value.Length <= 512 ? stackalloc char[value.Length] : new char[value.Length];

        for (var i = 0; i < value.Length; i++)
            buffer[i] = value[i] is >= 'A' and <= 'Z' ? (char)(value[i] + 32) : value[i];

        return new string(buffer);
    }
}
