using System;
using System.Globalization;
using System.Linq;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>
/// A SemVer 2.0 version, read from a Lapis version (<c>0.2.0</c>, <c>0.2.0-dev.stage2+6219656e</c>) or a release
/// tag (<c>lapis-v0.2.0</c>, <c>v0.2.0</c>). Compared by SemVer precedence: build metadata is ignored, and a
/// prerelease comes before its release, so a dev build of 0.2.0 is offered the 0.2.0 release.
/// </summary>
public sealed record LapisSemVer(int Major, int Minor, int Patch, string Prerelease) : IComparable<LapisSemVer>
{
    /// <summary>Tag prefixes stripped before parsing, longest first.</summary>
    private static readonly string[] Prefixes = ["lapis-v", "v"];

    public static LapisSemVer? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var value = text.Trim();

        foreach (var prefix in Prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }
        }

        var plus = value.IndexOf('+');
        if (plus >= 0)
            value = value[..plus];

        var prerelease = string.Empty;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = value[(dash + 1)..];
            value = value[..dash];

            if (prerelease.Length == 0 || prerelease.Split('.').Any(p => p.Length == 0))
                return null;
        }

        var parts = value.Split('.');
        if (parts.Length is < 2 or > 3)
            return null;

        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }

        return new LapisSemVer(numbers[0], numbers[1], numbers[2], prerelease);
    }

    public bool IsPrerelease => Prerelease.Length > 0;

    public int CompareTo(LapisSemVer? other)
    {
        if (other is null)
            return 1;

        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0)
            return core;

        // A release outranks any of its prereleases
        if (!IsPrerelease || !other.IsPrerelease)
            return other.IsPrerelease.CompareTo(IsPrerelease);

        var mine = Prerelease.Split('.');
        var theirs = other.Prerelease.Split('.');

        for (var i = 0; i < Math.Min(mine.Length, theirs.Length); i++)
        {
            var a = mine[i];
            var b = theirs[i];
            var aNumeric = int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var aNumber);
            var bNumeric = int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bNumber);

            var result = (aNumeric, bNumeric) switch
            {
                (true, true) => aNumber.CompareTo(bNumber),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a, b),
            };

            if (result != 0)
                return Math.Sign(result);
        }

        return mine.Length.CompareTo(theirs.Length);
    }

    public static bool operator >(LapisSemVer a, LapisSemVer b) => a.CompareTo(b) > 0;

    public static bool operator <(LapisSemVer a, LapisSemVer b) => a.CompareTo(b) < 0;

    public override string ToString() => IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";
}
