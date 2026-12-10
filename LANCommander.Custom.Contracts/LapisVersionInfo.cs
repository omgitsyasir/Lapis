using System.Reflection;

namespace LANCommander.Custom.Contracts;

/// <summary>
/// Lapis's version beside the LANCommander version it's based on, both stamped into this assembly from
/// <c>Lapis.Version.props</c> at build time. Display only: compatibility checks and the updater keep using
/// the LANCommander base version, which every assembly still carries as its own version.
/// </summary>
public static class LapisVersionInfo
{
    /// <summary>The product name.</summary>
    public const string ProductName = "Lapis";

    /// <summary>The GitHub owner and repository Lapis releases are published to.</summary>
    public const string RepositoryOwner = "omgitsyasir";

    /// <inheritdoc cref="RepositoryOwner"/>
    public const string RepositoryName = "Lapis";

    /// <summary>The project's GitHub page.</summary>
    public const string RepositoryUrl = "https://github.com/" + RepositoryOwner + "/" + RepositoryName;

    /// <summary>The upstream project Lapis is a fork of.</summary>
    public const string UpstreamRepositoryUrl = "https://github.com/LANCommander/LANCommander";

    /// <summary>Response header carrying <see cref="Version"/> on every Lapis server response.</summary>
    public const string VersionHeader = "X-Lapis-Version";

    static readonly IReadOnlyDictionary<string, string?> Metadata = typeof(LapisVersionInfo).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .GroupBy(a => a.Key)
        .ToDictionary(g => g.Key, g => g.Last().Value);

    /// <summary>
    /// Lapis's own version: <c>0.2.0</c> for a release build, <c>0.2.0-dev.stage1+6219656e</c> (milestone and
    /// commit) for any other build. See <c>Lapis.Version.props</c>.
    /// </summary>
    public static string Version { get; } = Read("LapisVersion") ?? "0.0.0";

    /// <summary>The milestone in progress when this build was made, e.g. <c>stage1</c>; empty if none.</summary>
    public static string Milestone { get; } = Read("LapisMilestone") ?? string.Empty;

    /// <summary>True for builds that aren't a tagged release (their <see cref="Version"/> has a prerelease part).</summary>
    public static bool IsDevBuild { get; } = Version.Contains("-dev", StringComparison.Ordinal);

    /// <summary>The LANCommander version this build is based on, e.g. <c>2.2.1</c>.</summary>
    public static string LANCommanderVersion { get; } = Read("LANCommanderVersion")
        ?? typeof(LapisVersionInfo).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

    /// <summary>
    /// The API compatibility version sent as <c>X-API-Version</c>, e.g. <c>2.2.1</c>. Kept apart from the
    /// assembly version; see <c>LapisApiVersion</c> in <c>Lapis.Version.props</c>.
    /// </summary>
    public static string ApiVersion { get; } = Read("ApiVersion") ?? LANCommanderVersion;

    /// <summary><c>Lapis v0.1.0</c>.</summary>
    public static string ShortDisplay { get; } = $"{ProductName} v{Version}";

    /// <summary><c>Lapis v0.1.0 (based on LANCommander v2.2.1)</c>.</summary>
    public static string Display { get; } = $"{ShortDisplay} (based on LANCommander v{LANCommanderVersion})";

    static string? Read(string key) =>
        Metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}
