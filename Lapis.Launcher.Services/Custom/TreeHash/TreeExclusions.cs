using System.Text;

namespace Lapis.Launcher.Services.Custom.TreeHash;

/// <summary>
/// The exclusion patterns of <see cref="LapisTreeSpec"/>: anchored at the tree's root, <c>/</c>-separated,
/// matched against whole paths with ASCII letters case-insensitive (other letters exactly). In a segment
/// <c>*</c> matches any run of characters and <c>?</c> one character (Unicode code point); a <c>**</c> segment
/// matches any number of segments, none included. A pattern ending in <c>/</c> matches directories only; one
/// without matches files and directories. An excluded directory excludes everything under it, so an entry is
/// excluded when its path or any of its parent directories' is matched.
/// </summary>
public sealed class TreeExclusions
{
    private readonly List<(Rune[][] Segments, bool DirectoryOnly)> _patterns;

    public TreeExclusions(IEnumerable<string> effectivePatterns)
    {
        Patterns = LapisTreeSpec.NormalizePatterns(effectivePatterns);
        _patterns = Patterns.Select(p =>
        {
            var directoryOnly = p.EndsWith('/');
            var segments = p.TrimEnd('/').Split('/').Select(s => s.EnumerateRunes().ToArray()).ToArray();

            return (segments, directoryOnly);
        }).ToList();
    }

    /// <summary>The patterns, normalized, distinct and sorted: what goes into the root hash.</summary>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>Whether <paramref name="path"/> (normalized, <c>/</c>-separated) is matched itself.</summary>
    public bool Matches(string path, bool isDirectory)
    {
        var segments = LapisTreeSpec.AsciiLower(path).Split('/').Select(s => s.EnumerateRunes().ToArray()).ToArray();

        return _patterns.Any(p => (!p.DirectoryOnly || isDirectory) && MatchSegments(p.Segments, 0, segments, 0));
    }

    /// <summary>Whether a file or link at <paramref name="path"/> is excluded, by itself or a parent directory.</summary>
    public bool Excludes(string path)
    {
        if (Matches(path, isDirectory: false))
            return true;

        for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            if (Matches(path[..slash], isDirectory: true))
                return true;
        }

        return false;
    }

    private static bool MatchSegments(Rune[][] pattern, int p, Rune[][] path, int s)
    {
        while (p < pattern.Length)
        {
            if (IsDoubleStar(pattern[p]))
            {
                // ** at the end matches everything left (at least nothing)
                if (p == pattern.Length - 1)
                    return true;

                for (var skip = s; skip <= path.Length; skip++)
                {
                    if (MatchSegments(pattern, p + 1, path, skip))
                        return true;
                }

                return false;
            }

            if (s >= path.Length || !MatchSegment(pattern[p], path[s]))
                return false;

            p++;
            s++;
        }

        return s == path.Length;
    }

    private static bool IsDoubleStar(Rune[] segment) => segment.Length == 2 && segment[0].Value == '*' && segment[1].Value == '*';

    /// <summary>Glob match of one segment, <c>*</c> and <c>?</c>, iterative with backtracking to the last <c>*</c>.</summary>
    private static bool MatchSegment(Rune[] pattern, Rune[] text)
    {
        int p = 0, t = 0, star = -1, mark = 0;

        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p].Value == '?' || (pattern[p].Value != '*' && pattern[p] == text[t])))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p].Value == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p].Value == '*')
            p++;

        return p == pattern.Length;
    }
}
