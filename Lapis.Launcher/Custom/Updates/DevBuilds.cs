using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>
/// Development builds all come from the one rolling <c>dev-latest</c> release, so its tag never changes: a build is
/// told apart by its commit. A running build's commit is the <c>+{8 hex}</c> of its Lapis version; the release's is
/// read from its installer's file name (<c>Lapis-Setup-0.2.0-dev.stage2.{sha}-win-x64.exe</c>), else the release's
/// target commit, else its notes.
/// </summary>
public static partial class DevBuilds
{
    public const string Tag = "dev-latest";

    [GeneratedRegex(@"[-.]([0-9a-f]{7,40})-win-x64\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerCommit();

    [GeneratedRegex(@"^[0-9a-f]{7,40}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hex();

    [GeneratedRegex(@"Commit\W+`?([0-9a-f]{7,40})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesCommit();

    /// <summary>The commit in a build's version (<c>0.2.0-dev.stage2+6219656e</c> → <c>6219656e</c>); null for a release or a local build.</summary>
    public static string? CommitOfVersion(string? version)
    {
        var plus = version?.IndexOf('+') ?? -1;

        if (plus < 0 || version is null)
            return null;

        var commit = version[(plus + 1)..].Trim();
        return Hex().IsMatch(commit) ? commit.ToLowerInvariant() : null;
    }

    /// <summary>The commit a <c>dev-latest</c> release was built from, or null when none of its fields say.</summary>
    public static string? CommitOfRelease(GitHubRelease release)
    {
        if (UpdateAssetSelector.SelectInstaller(release) is { } installer && InstallerCommit().Match(installer.Name) is { Success: true } match)
            return match.Groups[1].Value.ToLowerInvariant();

        if (release.TargetCommitish is { } target && Hex().IsMatch(target))
            return target.ToLowerInvariant();

        return release.Body != null && NotesCommit().Match(release.Body) is { Success: true } notes ? notes.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>
    /// True when the release isn't the build that's running. Commits compare by their shorter prefix (the installer
    /// name carries 8 characters, a target 40). A build whose commit is unknown (a release, or built outside git)
    /// is offered the development build, since the player asked for them.
    /// </summary>
    public static bool IsDifferent(string? runningCommit, string? releaseCommit)
    {
        if (releaseCommit is null)
            return false;

        if (runningCommit is null)
            return true;

        var length = Math.Min(runningCommit.Length, releaseCommit.Length);
        return !string.Equals(runningCommit[..length], releaseCommit[..length], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The release's build as a short label (<c>dev 6219656e</c>).</summary>
    public static string Label(string? commit) => commit is null ? "development build" : $"dev {commit[..Math.Min(8, commit.Length)]}";
}
