using System.Text.Json;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Manifests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lapis.Launcher.Drivers.Depot;

/// <summary>The player's external tools: where the depot driver finds them (the launcher keeps them in records.db).</summary>
public interface IExternalToolSource
{
    IReadOnlyList<ExternalTool> List();

    /// <summary>The tools Discover offers: enabled, and able to run.</summary>
    IReadOnlyList<ExternalTool> Available();
}

/// <summary>
/// An <see cref="IManifestSourceProvider"/> over game folders on this computer: LapisPacker's
/// <c>lapis_manifest.json</c> (executables and save paths) in the folder <paramref name="folderOf"/> gives for a key.
/// </summary>
public sealed class LapisManifestFileSource(Func<CatalogKey, CancellationToken, Task<string?>> folderOf) : IManifestSourceProvider
{
    public string Key => "lapis-manifest-file";

    public string DisplayName => "Packaged games on this computer";

    public async Task<IReadOnlyList<GameManifestInfo>> GetManifestsAsync(CatalogKey key, CancellationToken cancellationToken = default)
    {
        var file = await folderOf(key, cancellationToken) is { } folder ? Path.Combine(folder, "lapis_manifest.json") : null;

        if (file == null || !File.Exists(file))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file).TrimStart('﻿'));
            var root = doc.RootElement;

            var executables = root.TryGetProperty("executables", out var exes) && exes.ValueKind == JsonValueKind.Array
                ? exes.EnumerateArray().Select(e => e.TryGetProperty("path", out var p) ? p.GetString() : null).OfType<string>().ToList()
                : [];

            var saves = root.TryGetProperty("saves", out var s) && s.ValueKind == JsonValueKind.Array
                ? s.EnumerateArray()
                    .Where(e => !e.TryGetProperty("kind", out var k) || k.GetString() != "config")
                    .Select(e => e.TryGetProperty("path", out var p) ? p.GetString() : null).OfType<string>().ToList()
                : [];

            return [new GameManifestInfo(key, Key, null, null, null, executables, saves, File.GetLastWriteTimeUtc(file))];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }
}

public static class DepotRegistration
{
    /// <summary>The depot acquisition driver (the caller registers an <see cref="IExternalToolSource"/>).</summary>
    public static IServiceCollection AddLapisDepotDriver(this IServiceCollection services)
    {
        services.TryAddSingleton<DepotAcquisitionDriver>();
        services.AddSingleton<Lapis.Launcher.Core.Acquisition.IAcquisitionDriver>(sp => sp.GetRequiredService<DepotAcquisitionDriver>());
        return services;
    }
}
