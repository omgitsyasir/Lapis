using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Core.Extensions;

/// <summary>
/// How a folder holds published extensions (a publisher's output, a peer's share, a local catalog):
/// <c>{root}/{id}/{version}/manifest.json</c> and the package's files under <c>files/</c>.
/// </summary>
public static class ExtensionFolderLayout
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static IReadOnlyList<ExtensionManifest> ReadManifests(string root)
    {
        if (!Directory.Exists(root))
            return [];

        var manifests = new List<ExtensionManifest>();

        foreach (var file in Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/').Split('/');

            if (relative.Length != 3)
                continue;

            try
            {
                if (JsonSerializer.Deserialize<ExtensionManifest>(File.ReadAllText(file), Json) is { } manifest
                    && manifest.Id == relative[0] && manifest.Version == relative[1])
                    manifests.Add(manifest);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // A broken manifest isn't offered
            }
        }

        return manifests;
    }

    /// <summary>Copies the manifest's files into <paramref name="destination"/> (unverified); false when one is missing.</summary>
    public static bool CopyFiles(string root, ExtensionManifest manifest, string destination)
    {
        var source = Path.Combine(root, manifest.Id, manifest.Version, "files");

        foreach (var file in manifest.Files)
        {
            if (!ExtensionManager.IsSafeRelativePath(file.Path))
                return false;

            var from = Path.Combine(source, file.Path.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(from))
                return false;

            var to = Path.Combine(destination, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
        }

        return true;
    }

    /// <summary>Writes a published package: its manifest and a copy of <paramref name="filesFolder"/>.</summary>
    public static void Publish(string root, ExtensionManifest manifest, string filesFolder)
    {
        var folder = Path.Combine(root, manifest.Id, manifest.Version);
        Directory.CreateDirectory(folder);

        foreach (var file in manifest.Files)
        {
            var to = Path.Combine(folder, "files", file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(filesFolder, file.Path.Replace('/', Path.DirectorySeparatorChar)), to, overwrite: true);
        }

        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(manifest, Json));
    }
}
