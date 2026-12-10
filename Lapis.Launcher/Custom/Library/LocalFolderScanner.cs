using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Library;

/// <summary>How a folder was recognised as a game, strongest first.</summary>
public enum LocalFolderKind
{
    /// <summary><c>.lapispacker/lapis.json</c>: packed by LapisPacker.</summary>
    LapisPacker,

    /// <summary><c>lapis_manifest.json</c>: LapisPacker's description of the game.</summary>
    LapisManifest,

    /// <summary><c>.lancommander/{gameId}/Manifest.yml</c>: installed by a LANCommander or Lapis launcher.</summary>
    LauncherManifest,

    /// <summary>Only executables: offered to the player, added once they confirm it.</summary>
    Plain,
}

/// <param name="Folder">Full path, as found.</param>
/// <param name="ExecutableCount">For a <see cref="LocalFolderKind.Plain"/> folder, how many programs it holds near the top.</param>
public sealed record LocalFolderFinding(
    string Folder,
    LocalFolderKind Kind,
    string Title,
    GameIdentity? StoreIdentity,
    IReadOnlyList<GameSavePath> SavePaths,
    IReadOnlyList<GameConfigPath> ConfigPaths,
    Guid? LauncherGameId = null,
    int ExecutableCount = 0);

/// <summary>
/// Looks at an install directory's sub-folders and says which are games (<see cref="LocalFolderProvider"/> adds
/// them) and which only might be (<see cref="LocalFolderKind.Plain"/>: folders with programs, which the player
/// confirms). Reads files only; never throws for one folder.
/// </summary>
public static class LocalFolderScanner
{
    /// <summary>How deep programs are looked for in a plain folder.</summary>
    private const int ExecutableDepth = 2;

    private static readonly EnumerationOptions TopLevel = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    /// <summary>Every sub-folder of <paramref name="root"/> that is, or might be, a game. Nothing when the root doesn't exist.</summary>
    public static IReadOnlyList<LocalFolderFinding> ScanRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return [];

        var result = new List<LocalFolderFinding>();

        IEnumerable<string> folders;

        try
        {
            folders = Directory.EnumerateDirectories(root, "*", TopLevel).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        foreach (var folder in folders.OrderBy(f => f, StringComparer.Ordinal))
        {
            if (Path.GetFileName(folder).StartsWith('.'))
                continue;

            if (Inspect(folder) is { } finding)
                result.Add(finding);
        }

        return result;
    }

    /// <summary>What <paramref name="folder"/> is, or null when it doesn't look like a game at all.</summary>
    public static LocalFolderFinding? Inspect(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return null;

            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            var manifest = LapisPackerManifest.TryRead(folder);
            var packed = LapisPackerState.TryRead(folder) != null;
            var (launcherId, launcherManifest) = ReadLauncherManifest(folder);

            var kind = packed ? LocalFolderKind.LapisPacker
                : manifest != null ? LocalFolderKind.LapisManifest
                : launcherManifest != null ? LocalFolderKind.LauncherManifest
                : LocalFolderKind.Plain;

            var executables = kind == LocalFolderKind.Plain ? CountExecutables(folder, ExecutableDepth) : 0;

            if (kind == LocalFolderKind.Plain && executables == 0)
                return null;

            var title = FirstNonBlank(manifest?.Title, launcherManifest?.Title, LocalFolderTitle.For(folder, name)) ?? "Game";
            GameIdentity? identity = manifest?.AppId is { } appId and > 0 ? GameIdentity.ForSteam(appId.ToString()) : null;

            var saves = new List<GameSavePath>();
            var configs = new List<GameConfigPath>();

            foreach (var entry in manifest?.Saves ?? [])
            {
                if (string.IsNullOrWhiteSpace(entry.Path) && string.IsNullOrWhiteSpace(entry.Regex))
                    continue;

                if (entry.IsConfig)
                    configs.Add(Fill(new GameConfigPath(), entry));
                else
                    saves.Add(Fill(new GameSavePath(), entry));
            }

            // A launcher manifest's own save paths, when there's no LapisPacker description
            if (manifest == null)
                saves.AddRange((launcherManifest?.SavePaths ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Path)).Select(p => new GameSavePath
                {
                    Path = p.Path,
                    Type = p.Type == SavePathType.Registry ? GamePathType.Registry : GamePathType.File,
                    WorkingDirectory = string.IsNullOrWhiteSpace(p.WorkingDirectory) ? null : p.WorkingDirectory,
                    IsRegex = p.IsRegex,
                    Platforms = p.Platforms == default ? null : p.Platforms.ToString(),
                }));

            return new LocalFolderFinding(Path.GetFullPath(folder), kind, title, identity, saves, configs, launcherId, executables);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A folder as a binding's external key: full path, no trailing separator, <c>/</c>-separated, lowercase on
    /// Windows (its file system ignores case); hashed when it would be longer than a key holds.
    /// </summary>
    public static string FolderKey(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Replace('\\', '/');

        if (OperatingSystem.IsWindows())
            path = path.ToLowerInvariant();

        return path.Length <= 256 ? path : "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }

    /// <summary>Whether two folder paths are the same folder, by <see cref="FolderKey"/>.</summary>
    public static bool SameFolder(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && FolderKey(a) == FolderKey(b);

    private static T Fill<T>(T path, LapisPackerFileEntry entry) where T : GamePathEntry
    {
        path.Path = string.IsNullOrWhiteSpace(entry.Regex) ? entry.Path : entry.Regex!;
        path.IsRegex = !string.IsNullOrWhiteSpace(entry.Regex);
        path.Type = entry.Registry ? GamePathType.Registry : GamePathType.File;
        path.Platforms = (entry.Windows, entry.Linux) switch
        {
            (true, true) => "Windows, Linux",
            (true, false) => "Windows",
            (false, true) => "Linux",
            _ => null,
        };
        path.Description = string.IsNullOrWhiteSpace(entry.Note) ? null : entry.Note;
        return path;
    }

    private static (Guid? Id, ManifestGame? Manifest) ReadLauncherManifest(string folder)
    {
        var metadata = Path.Combine(folder, ".lancommander");

        if (!Directory.Exists(metadata))
            return (null, null);

        foreach (var candidate in Directory.EnumerateDirectories(metadata, "*", TopLevel).OrderBy(d => d, StringComparer.Ordinal))
        {
            if (!Guid.TryParse(Path.GetFileName(candidate), out var id) || !ManifestHelper.Exists(folder, id))
                continue;

            try
            {
                if (ManifestHelper.Read<ManifestGame>(folder, id) is { } manifest)
                    return (id, manifest);
            }
            catch
            {
                // A damaged manifest: try the next
            }
        }

        return (null, null);
    }

    private static int CountExecutables(string folder, int depth) => FindExecutables(folder, depth).Count;

    /// <summary>
    /// The programs in <paramref name="folder"/> and <paramref name="depth"/> - 1 levels below it (dot-folders,
    /// installers and uninstallers left out), as full paths, a folder's own programs before its sub-folders'.
    /// </summary>
    public static IReadOnlyList<string> FindExecutables(string folder, int depth = ExecutableDepth)
    {
        var found = new List<string>();
        Collect(folder, depth, found);
        return found;

        static void Collect(string folder, int depth, List<string> found)
        {
            try
            {
                found.AddRange(Directory.EnumerateFiles(folder, "*", TopLevel).Where(IsExecutable).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));

                if (depth > 1)
                    foreach (var child in Directory.EnumerateDirectories(folder, "*", TopLevel).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                        if (!Path.GetFileName(child).StartsWith('.'))
                            Collect(child, depth - 1, found);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A Windows program, a Linux game binary or launch script.</summary>
    internal static bool IsExecutable(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();

        if (extension is ".exe" or ".x86_64" or ".x86" or ".sh" or ".appimage")
            return !IsInstallerOrTool(Path.GetFileNameWithoutExtension(file));

        // An ELF with no extension, marked executable
        if (extension.Length == 0 && !OperatingSystem.IsWindows())
        {
            try
            {
                if ((File.GetUnixFileMode(file) & UnixFileMode.UserExecute) == 0)
                    return false;

                Span<byte> magic = stackalloc byte[4];
                using var stream = File.OpenRead(file);

                return stream.Read(magic) == 4 && magic.SequenceEqual("\u007fELF"u8);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Redistributable installers and uninstallers don't make a folder a game.</summary>
    private static bool IsInstallerOrTool(string name)
    {
        var lower = name.ToLowerInvariant();

        return lower.StartsWith("unins") || lower.StartsWith("vcredist") || lower.StartsWith("vc_redist")
               || lower.StartsWith("dxsetup") || lower.StartsWith("dotnetfx") || lower.StartsWith("oalinst")
               || lower.Contains("crashhandler") || lower.Contains("crashreport") || lower == "setup" || lower == "install";
    }

    private static string? FirstNonBlank(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
