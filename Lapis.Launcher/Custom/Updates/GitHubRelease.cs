using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>One file attached to a GitHub release.</summary>
public sealed record GitHubReleaseAsset(string Name, string DownloadUrl, long Size);

/// <summary>The parts of a GitHub release the updater reads.</summary>
public sealed record GitHubRelease(
    string TagName,
    string? Name,
    string? Body,
    string? HtmlUrl,
    bool Prerelease,
    bool Draft,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<GitHubReleaseAsset> Assets,
    string? TargetCommitish = null)
{
    /// <summary>The tag's version (<c>lapis-v0.2.0</c> → 0.2.0), or null for a tag that isn't one.</summary>
    public LapisSemVer? Version => LapisSemVer.TryParse(TagName);
}

/// <summary>Reads GitHub's release JSON (<c>GET /repos/{owner}/{repo}/releases/latest</c>), field by field.</summary>
public static class GitHubReleaseParser
{
    /// <summary>The release, or null when the JSON isn't a release (no tag, not an object, malformed).</summary>
    public static GitHubRelease? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static GitHubRelease? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || String(root, "tag_name") is not { Length: > 0 } tag)
            return null;

        var assets = new List<GitHubReleaseAsset>();

        if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;

                if (String(asset, "name") is { Length: > 0 } name && String(asset, "browser_download_url") is { Length: > 0 } url)
                {
                    var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var bytes) ? bytes : 0;
                    assets.Add(new GitHubReleaseAsset(name, url, size));
                }
            }
        }

        DateTimeOffset? published = String(root, "published_at") is { } text && DateTimeOffset.TryParse(text, out var when) ? when : null;

        return new GitHubRelease(tag, String(root, "name"), String(root, "body"), String(root, "html_url"),
            Bool(root, "prerelease"), Bool(root, "draft"), published, assets, String(root, "target_commitish"));
    }

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>Picks the Windows installer and its checksum from a release's assets.</summary>
public static partial class UpdateAssetSelector
{
    [GeneratedRegex(@"^Lapis-Setup-.+-win-x64\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerName();

    [GeneratedRegex(@"\b([0-9a-fA-F]{64})\b")]
    private static partial Regex Sha256Hex();

    /// <summary>The <c>Lapis-Setup-*-win-x64.exe</c> asset, or null if the release has none.</summary>
    public static GitHubReleaseAsset? SelectInstaller(GitHubRelease release)
        => release.Assets.FirstOrDefault(a => InstallerName().IsMatch(a.Name));

    /// <summary>The installer's <c>{name}.sha256</c> asset, or null if the release has none.</summary>
    public static GitHubReleaseAsset? SelectChecksum(GitHubRelease release, GitHubReleaseAsset installer)
        => release.Assets.FirstOrDefault(a => string.Equals(a.Name, installer.Name + ".sha256", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The hash in a <c>.sha256</c> file, lowercase: a bare hash, or <c>sha256sum</c>'s <c>{hash}  {name}</c>. When
    /// the file lists several, the line naming <paramref name="fileName"/> wins. Null if there's none.
    /// </summary>
    public static string? ParseChecksum(string? text, string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var line = (fileName == null ? null : lines.FirstOrDefault(l => l.Contains(fileName, StringComparison.OrdinalIgnoreCase)))
            ?? lines.FirstOrDefault(l => Sha256Hex().IsMatch(l));

        return line != null && Sha256Hex().Match(line) is { Success: true } match ? match.Groups[1].Value.ToLowerInvariant() : null;
    }
}
