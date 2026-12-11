namespace Lapis.Launcher.Core.Extensions;

public enum ExtensionKind
{
    Overlay,
    Discover,
    ManifestSource,
    Acquisition,
    SaveSync,

    /// <summary>Data only: save-path/config presets, bridge profiles, Discover source configs.</summary>
    Preset,
}

/// <summary>
/// A package that adds a capability. Every file is listed with its BLAKE3 hash; executable packages are signed by
/// their publisher.
/// </summary>
/// <param name="EntryPoints">Files the launcher loads or runs (empty for data-only packages).</param>
/// <param name="Platforms"><c>windows</c>, <c>linux</c>, <c>macos</c>; empty for all.</param>
/// <param name="PublisherKey">The publisher's public key (base64), for executable packages.</param>
/// <param name="Signature">The publisher's signature over the manifest's canonical form (base64).</param>
public sealed record ExtensionManifest(
    string Id,
    string Version,
    ExtensionKind Kind,
    string DisplayName,
    IReadOnlyList<ExtensionFile> Files,
    IReadOnlyList<string> EntryPoints,
    IReadOnlyList<string> Platforms,
    string? PublisherKey = null,
    string? Signature = null)
{
    /// <summary>Anything in it can run code (an entry point, a DLL, a program, a script).</summary>
    public bool IsExecutable
        => EntryPoints.Count > 0
           || Kind is ExtensionKind.Overlay or ExtensionKind.Acquisition
           || Files.Any(f => ExecutableExtensions.Contains(System.IO.Path.GetExtension(f.Path), StringComparer.OrdinalIgnoreCase));

    private static readonly string[] ExecutableExtensions = [".dll", ".exe", ".so", ".dylib", ".ps1", ".sh", ".bat", ".cmd", ".py", ".com"];
}

/// <param name="Blake3">Lowercase hex BLAKE3 of the file's bytes.</param>
public sealed record ExtensionFile(string Path, long Size, string Blake3);

/// <summary>Where extensions come from: a server, a paired peer, a folder.</summary>
public interface IExtensionSource
{
    string Key { get; }

    /// <summary>Where it comes from; a peer's executable packages never install without the player's approval.</summary>
    ExtensionOrigin Origin { get; }

    string DisplayName { get; }

    Task<IReadOnlyList<ExtensionManifest>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Downloads the package's files into <paramref name="destination"/> (unverified: the caller checks hashes).</summary>
    Task<bool> DownloadAsync(ExtensionManifest manifest, string destination, CancellationToken cancellationToken = default);
}
