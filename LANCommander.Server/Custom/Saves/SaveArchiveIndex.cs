using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LANCommander.Custom.Contracts.Saves;
using LANCommander.SDK.Helpers;

namespace LANCommander.Server.Custom.Saves;

/// <summary>
/// What a save archive holds, read from the zip upstream's launchers upload (<c>SavePacker</c>):
/// <c>Manifest.yml</c> (the game manifest, with its save paths), <c>Files/{savePathId}/...</c> (legacy
/// <c>Saves/</c>) and <c>_registry{n}.reg</c>. Stored as JSON in <c>Lapis_SaveMetadata.IndexJson</c>.
/// </summary>
public sealed class SaveArchiveIndex
{
    /// <summary>Most files kept per save path; the rest are counted.</summary>
    public const int MaxFilesPerPath = 2000;

    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public List<SavePathContents> Paths { get; set; } = [];

    public List<string> RegistryFiles { get; set; } = [];

    public int FileCount { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static SaveArchiveIndex? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<SaveArchiveIndex>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a save zip. Throws when it isn't one.</summary>
    public static SaveArchiveIndex Read(Stream zip)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var index = new SaveArchiveIndex();
        var byId = new Dictionary<Guid, SavePathContents>();

        var manifestEntry = archive.GetEntry(ManifestHelper.ManifestFilename)
                            ?? archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, ManifestHelper.ManifestFilename, StringComparison.OrdinalIgnoreCase));

        if (manifestEntry != null)
        {
            using var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8);

            if (ManifestHelper.TryDeserialize<SDK.Models.Manifest.Game>(reader.ReadToEnd(), out var manifest) && manifest?.SavePaths != null)
            {
                foreach (var savePath in manifest.SavePaths)
                {
                    var contents = new SavePathContents
                    {
                        Id = savePath.Id,
                        Type = savePath.Type.ToString(),
                        Path = savePath.Path ?? "",
                        WorkingDirectory = savePath.WorkingDirectory,
                        IsRegex = savePath.IsRegex,
                        Platforms = savePath.Platforms.ToString(),
                    };

                    index.Paths.Add(contents);
                    byId.TryAdd(savePath.Id, contents);
                }
            }
        }

        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');

            if (name.EndsWith('/'))
                continue;

            if (name.StartsWith("_registry", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".reg", StringComparison.OrdinalIgnoreCase))
            {
                index.RegistryFiles.Add(name);
                continue;
            }

            var root = name.StartsWith("Files/", StringComparison.OrdinalIgnoreCase) ? "Files/"
                : name.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase) ? "Saves/"
                : null;

            if (root == null)
                continue;

            var rest = name[root.Length..];
            var slash = rest.IndexOf('/');

            if (slash <= 0 || !Guid.TryParse(rest[..slash], out var savePathId))
                continue;

            if (!byId.TryGetValue(savePathId, out var path))
            {
                // A path the manifest doesn't list (edited since, or no manifest): shown by its id
                path = new SavePathContents { Id = savePathId, Path = savePathId.ToString() };
                byId[savePathId] = path;
                index.Paths.Add(path);
            }

            path.FileCount++;
            index.FileCount++;

            if (path.Files.Count < MaxFilesPerPath)
                path.Files.Add(new SaveFileInfo
                {
                    Path = rest[(slash + 1)..],
                    Size = entry.Length,
                    LastModified = entry.LastWriteTime.UtcDateTime,
                });
            else
                path.Truncated = true;
        }

        foreach (var path in index.Paths)
            path.Files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));

        return index;
    }

    /// <summary>A copy without file lists, for listings.</summary>
    public SaveArchiveIndex WithoutFiles() => new()
    {
        RegistryFiles = RegistryFiles,
        FileCount = FileCount,
        Paths = Paths.Select(p => new SavePathContents
        {
            Id = p.Id,
            Type = p.Type,
            Path = p.Path,
            WorkingDirectory = p.WorkingDirectory,
            IsRegex = p.IsRegex,
            Platforms = p.Platforms,
            FileCount = p.FileCount,
            Truncated = p.Truncated,
        }).ToList(),
    };
}
