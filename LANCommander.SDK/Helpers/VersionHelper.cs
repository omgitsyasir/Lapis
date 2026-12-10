using System;
using System.Linq;
using System.Reflection;
using Semver;

namespace LANCommander.SDK.Helpers;

public static class VersionHelper
{
    /// <summary>
    /// Environment variable that overrides the version this client reports. Intended for local
    /// debugging against a server on a different release, where a source build would otherwise
    /// report a version that trips the major-version compatibility gate.
    /// </summary>
    public const string VersionEnvironmentVariable = "LANCOMMANDER_VERSION";

    /// <summary>
    /// Set to <c>1</c> or <c>true</c> to stop the SDK from rejecting responses from a server
    /// whose major version differs from this client's.
    /// </summary>
    public const string SkipCompatibilityCheckEnvironmentVariable = "LANCOMMANDER_SKIP_VERSION_CHECK";

    // The executing assembly's version never changes during the process lifetime, but computing
    // it involves reflection (Assembly.GetExecutingAssembly().GetName()) which is surprisingly
    // costly when called repeatedly (e.g. once or twice per API request). Cache it once.
    private static readonly SemVersion _sdkVersion =
        SemVersion.FromVersion(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0));

    private static readonly bool _enforceCompatibility = ResolveEnforceCompatibility();

    private static SemVersion? _currentVersion;

    /// <summary>
    /// Gets the version this build identifies as (updater, plugin host checks, manifests). API
    /// compatibility uses <see cref="GetApiVersion"/> instead.
    /// </summary>
    /// <remarks>
    /// Resolution order: the <see cref="VersionEnvironmentVariable"/> override, then the entry
    /// assembly's informational version, then the SDK assembly's version.
    /// </remarks>
    public static SemVersion GetCurrentVersion()
    {
        return _currentVersion ??= Resolve(
            Environment.GetEnvironmentVariable(VersionEnvironmentVariable),
            Assembly.GetEntryAssembly());
    }

    /// <summary>
    /// Assembly metadata key (<see cref="AssemblyMetadataAttribute"/>) on the entry assembly holding the API
    /// compatibility version, stamped from <c>LapisApiVersion</c> in <c>Lapis.Version.props</c>.
    /// </summary>
    public const string ApiVersionMetadataKey = "ApiVersion";

    private static SemVersion? _apiVersion;

    /// <summary>
    /// Gets the API compatibility version: the value sent as <c>X-API-Version</c> and compared against the
    /// server's. Kept apart from <see cref="GetCurrentVersion"/> (the build's own version, used by the updater,
    /// plugin host checks and manifests) so the assembly version can change without breaking compatibility.
    /// </summary>
    /// <remarks>
    /// Resolution order: the <see cref="VersionEnvironmentVariable"/> override, then the entry assembly's
    /// <see cref="ApiVersionMetadataKey"/> metadata, then <see cref="GetCurrentVersion"/>.
    /// </remarks>
    public static SemVersion GetApiVersion()
    {
        return _apiVersion ??= ResolveApiVersion(
            Environment.GetEnvironmentVariable(VersionEnvironmentVariable),
            Assembly.GetEntryAssembly());
    }

    /// <summary>
    /// Resolves the API compatibility version: an explicit override, then the entry assembly's
    /// <see cref="ApiVersionMetadataKey"/> metadata, then <see cref="Resolve"/>.
    /// </summary>
    public static SemVersion ResolveApiVersion(string? overrideValue, Assembly? entryAssembly)
    {
        if (!string.IsNullOrWhiteSpace(overrideValue)
            && SemVersion.TryParse(overrideValue.Trim(), SemVersionStyles.Any, out var overridden))
            return overridden.WithoutMetadata();

        var apiVersion = entryAssembly
            ?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .LastOrDefault(a => a.Key == ApiVersionMetadataKey)
            ?.Value;

        if (!string.IsNullOrWhiteSpace(apiVersion)
            && SemVersion.TryParse(apiVersion.Trim(), SemVersionStyles.Any, out var stamped))
            return stamped.WithoutMetadata();

        return Resolve(null, entryAssembly);
    }

    /// <summary>
    /// Resolves the version to advertise to the server, preferring an explicit override, then the
    /// entry assembly's informational version, then this SDK assembly's version.
    /// </summary>
    /// <param name="overrideValue">An explicit version, e.g. from an environment variable. Ignored when null, blank or unparseable.</param>
    /// <param name="entryAssembly">The assembly to read <see cref="AssemblyInformationalVersionAttribute"/> from. May be null.</param>
    public static SemVersion Resolve(string? overrideValue, Assembly? entryAssembly)
    {
        if (!string.IsNullOrWhiteSpace(overrideValue)
            && SemVersion.TryParse(overrideValue.Trim(), SemVersionStyles.Any, out var overridden))
            return overridden.WithoutMetadata();

        // The SDK appends the commit hash as source revision metadata (e.g. "2.1.11+abc1234") when no
        // explicit informational version is stamped. Semver treats that as build metadata, but strip it
        // anyway so the reported version stays readable in logs and headers.
        var informationalVersion = entryAssembly
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informationalVersion)
            && SemVersion.TryParse(informationalVersion.Trim(), SemVersionStyles.Any, out var entryVersion))
            return entryVersion.WithoutMetadata();

        return _sdkVersion;
    }

    /// <summary>
    /// Whether an API version mismatch between this client and the server should be treated as a
    /// hard failure. False for local development builds and when
    /// <see cref="SkipCompatibilityCheckEnvironmentVariable"/> is set.
    /// </summary>
    public static bool EnforceCompatibility => _enforceCompatibility;

    private static bool ResolveEnforceCompatibility()
    {
        var value = Environment.GetEnvironmentVariable(SkipCompatibilityCheckEnvironmentVariable)?.Trim();

        if (!string.IsNullOrEmpty(value))
            return !(value == "1" || (bool.TryParse(value, out var skip) && skip));

#if DEBUG
        return false;
#else
        return true;
#endif
    }
}
