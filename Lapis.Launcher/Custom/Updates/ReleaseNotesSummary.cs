using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>
/// A short, plain-text summary of a release's Markdown notes for the updates card: the <c>## Changes</c> section
/// when there is one (Lapis's notes open with a downloads table), without tables, code blocks or link markup.
/// </summary>
public static partial class ReleaseNotesSummary
{
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\s*\(`?[0-9a-f]{7,40}`?\)\s*$")]
    private static partial Regex TrailingCommit();

    public static string Summarize(string? markdown, int maxLength = 600)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return string.Empty;

        var lines = markdown.Replace("\r\n", "\n").Split('\n');

        var changes = Array.FindIndex(lines, l => l.TrimStart().StartsWith("## ", StringComparison.Ordinal)
            && l.Contains("Changes", StringComparison.OrdinalIgnoreCase));

        if (changes >= 0)
            lines = lines[(changes + 1)..];

        var kept = new List<string>();
        var inCode = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }

            if (inCode || line.StartsWith('|') || line.StartsWith("**Full changelog", StringComparison.OrdinalIgnoreCase))
                continue;

            line = Link().Replace(line, "$1");
            line = TrailingCommit().Replace(line, "");
            line = line.Replace("**", "").Replace("`", "").TrimStart('#').Trim();

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                line = "• " + line[2..];

            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0))
                continue;

            kept.Add(line);
        }

        var text = string.Join('\n', kept).Trim();

        if (text.Length <= maxLength)
            return text;

        var cut = text.LastIndexOf('\n', maxLength);
        return (cut > maxLength / 2 ? text[..cut] : text[..maxLength]).TrimEnd() + "\n…";
    }
}
