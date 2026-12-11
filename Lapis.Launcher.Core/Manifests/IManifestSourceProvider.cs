using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Manifests;

/// <summary>
/// Where a game's install manifest can come from besides its server: a depot's manifest feed, LapisPacker's
/// <c>lapis_manifest.json</c>, a peer's share. A manifest says which files make a version (by tree hash), where
/// saves and configs live, and which executables to run.
/// </summary>
public interface IManifestSourceProvider
{
    string Key { get; }

    string DisplayName { get; }

    /// <summary>The manifests it knows for <paramref name="key"/>, newest first.</summary>
    Task<IReadOnlyList<GameManifestInfo>> GetManifestsAsync(CatalogKey key, CancellationToken cancellationToken = default);
}

/// <param name="TreeHash">The base layer's <c>lapis-tree-v1</c> hash this manifest describes.</param>
public sealed record GameManifestInfo(
    CatalogKey Key,
    string ProviderKey,
    string? Version,
    string? TreeHash,
    long? SizeBytes,
    IReadOnlyList<string> Executables,
    IReadOnlyList<string> SavePaths,
    DateTime? PublishedOn = null);
