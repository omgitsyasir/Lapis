using System.Net.Http.Json;
using System.Text.Json;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.Overlays;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.Extensions;

/// <summary>A folder of published extensions (<see cref="ExtensionFolderLayout"/>).</summary>
public sealed class FolderExtensionSource(string key, string displayName, Func<string> root) : IExtensionSource
{
    public string Key => key;

    public string DisplayName => displayName;

    public ExtensionOrigin Origin => ExtensionOrigin.Folder;

    public Task<IReadOnlyList<ExtensionManifest>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(ExtensionFolderLayout.ReadManifests(root()));

    public Task<bool> DownloadAsync(ExtensionManifest manifest, string destination, CancellationToken cancellationToken = default)
        => Task.FromResult(ExtensionFolderLayout.CopyFiles(root(), manifest, destination));
}

/// <summary>
/// A Lapis server's extension catalog: <c>GET /api/Custom/Extensions</c> lists manifests, and
/// <c>GET /api/Custom/Extensions/{id}/{version}/files/{path}</c> serves each file. The server side belongs to the
/// server rework; a server without it answers with HTML or an error, which reads as an empty catalog.
/// </summary>
public sealed class ServerExtensionSource(Func<HttpClient?> client, ILogger<ServerExtensionSource>? logger = null) : IExtensionSource
{
    public const string SourceKey = "lapis-server";
    public const string ListRoute = "/api/Custom/Extensions";

    public string Key => SourceKey;

    public string DisplayName => "Your Lapis server";

    public ExtensionOrigin Origin => ExtensionOrigin.Server;

    public async Task<IReadOnlyList<ExtensionManifest>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (client() is not { } http)
            return [];

        try
        {
            using var response = await http.GetAsync(ListRoute, cancellationToken);

            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/json")
                return [];

            return await response.Content.ReadFromJsonAsync<List<ExtensionManifest>>(ExtensionFolderLayout.Json, cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogDebug(ex, "[Extensions] The server's catalog couldn't be read");
            return [];
        }
    }

    public async Task<bool> DownloadAsync(ExtensionManifest manifest, string destination, CancellationToken cancellationToken = default)
    {
        if (client() is not { } http)
            return false;

        try
        {
            foreach (var file in manifest.Files)
            {
                if (!ExtensionManager.IsSafeRelativePath(file.Path))
                    return false;

                using var response = await http.GetAsync($"{ListRoute}/{Uri.EscapeDataString(manifest.Id)}/{Uri.EscapeDataString(manifest.Version)}/files/{string.Join('/', file.Path.Split('/').Select(Uri.EscapeDataString))}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!response.IsSuccessStatusCode)
                    return false;

                var to = Path.Combine(destination, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                await using var output = File.Create(to);
                await response.Content.CopyToAsync(output, cancellationToken);
            }

            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            logger?.LogDebug(ex, "[Extensions] A package couldn't be downloaded");
            return false;
        }
    }
}

/// <summary>Builds a manifest for a folder of files: every file's size and BLAKE3, ready to sign.</summary>
public static class ExtensionPackager
{
    public static async Task<ExtensionManifest> DescribeAsync(
        string folder,
        string id,
        string version,
        ExtensionKind kind,
        string displayName,
        IFileHasher hasher,
        IReadOnlyList<string>? entryPoints = null,
        IReadOnlyList<string>? platforms = null,
        CancellationToken cancellationToken = default)
    {
        var files = new List<ExtensionFile>();

        foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var (hash, size) = await hasher.HashFileAsync(path, cancellationToken);
            files.Add(new ExtensionFile(Path.GetRelativePath(folder, path).Replace('\\', '/'), size, hash));
        }

        return new ExtensionManifest(id, version, kind, displayName, files, entryPoints ?? [], platforms ?? []);
    }
}

public static class ExtensionsRegistration
{
    /// <summary>The Ed25519 verifier and the manager. The caller registers the sources (<see cref="IExtensionSource"/>), the state store, a hasher and the install root (<see cref="ExtensionsOptions"/>).</summary>
    public static IServiceCollection AddLapisExtensionsDriver(this IServiceCollection services)
    {
        services.TryAddSingleton<ISignatureVerifier, Ed25519SignatureVerifier>();
        services.TryAddSingleton(sp => new ExtensionManager(
            sp.GetServices<IExtensionSource>(),
            sp.GetRequiredService<IExtensionStateStore>(),
            sp.GetRequiredService<IFileHasher>(),
            sp.GetRequiredService<ISignatureVerifier>(),
            sp.GetRequiredService<ExtensionsOptions>().Root,
            sp.GetServices<IExtensionActivator>(),
            sp.GetService<ILogger<ExtensionManager>>()));
        return services;
    }
}

public sealed record ExtensionsOptions
{
    /// <summary>Where installed extensions live (<c>{data}/Extensions</c>).</summary>
    public string Root { get; init; } = "";
}
