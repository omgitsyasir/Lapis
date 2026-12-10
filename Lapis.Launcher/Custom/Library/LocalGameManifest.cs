using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using ManifestAction = Lapis.SDK.Models.Manifest.Action;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;
using ManifestSavePath = Lapis.SDK.Models.Manifest.SavePath;

namespace Lapis.Launcher.Custom.Library;

/// <summary>Where a record-only game's launch manifest came from.</summary>
public enum LocalManifestSource
{
    /// <summary>Already at <c>.lancommander/{recordId}/Manifest.yml</c>: kept as it is, so the player can edit it.</summary>
    Existing,

    /// <summary>Copied from another launcher install's manifest in the folder (its actions and save paths).</summary>
    LauncherManifest,

    /// <summary>Made from <c>lapis_manifest.json</c>'s executables.</summary>
    LapisPacker,

    /// <summary>Made from the programs found in the folder.</summary>
    Programs,
}

/// <summary>
/// The SDK manifest a record-only game runs with: what <c>GameClient.RunAsync</c> reads for its actions, save
/// paths and scripts. Pure apart from reading the folder.
/// </summary>
public static class LocalGameManifest
{
    /// <summary>
    /// The manifest for <paramref name="record"/> installed at <paramref name="folder"/>, or null when nothing in
    /// the folder can be run. <paramref name="platform"/> is the platform the launcher runs on.
    /// </summary>
    public static (ManifestGame Manifest, LocalManifestSource Source)? Build(GameRecord record, string folder, RuntimePlatform platform)
    {
        if (ReadExisting(folder, record.Id) is { } existing)
            return (existing, LocalManifestSource.Existing);

        var manifest = new ManifestGame
        {
            Id = record.Id,
            Title = record.Title,
            SortTitle = record.SortTitle,
        };

        manifest.SavePaths = RecordSavePaths(record);

        if (OtherLauncherManifest(folder, record.Id) is { Actions.Count: > 0 } other)
        {
            manifest.Actions = other.Actions.Select(Copy).ToList();

            if (other.SavePaths is { Count: > 0 })
                manifest.SavePaths = other.SavePaths.ToList();

            return (manifest, LocalManifestSource.LauncherManifest);
        }

        var packer = LapisPackerManifest.TryRead(folder);
        var fromPacker = PackerActions(packer, folder, platform);

        if (fromPacker.Count > 0)
        {
            manifest.Actions = fromPacker;
            return (manifest, LocalManifestSource.LapisPacker);
        }

        var fromPrograms = ProgramActions(folder, record.Title, platform);

        if (fromPrograms.Count == 0)
            return null;

        manifest.Actions = fromPrograms;
        return (manifest, LocalManifestSource.Programs);
    }

    /// <summary>Whether a program runs here: natively, or a Windows one through a compatibility runner on Linux.</summary>
    public static bool RunsOn(RuntimePlatform programPlatform, RuntimePlatform platform)
        => programPlatform == RuntimePlatform.None
           || programPlatform.HasFlag(platform)
           || (platform == RuntimePlatform.Linux && programPlatform.HasFlag(RuntimePlatform.Windows));

    /// <summary>The platform the launcher runs on.</summary>
    public static RuntimePlatform CurrentPlatform
        => OperatingSystem.IsWindows() ? RuntimePlatform.Windows
            : OperatingSystem.IsMacOS() ? RuntimePlatform.macOS
            : RuntimePlatform.Linux;

    /// <summary>An action's path as the SDK expands it: <c>{InstallDir}</c> then the path below the folder.</summary>
    public static string InstallPath(string relative)
        => "{InstallDir}" + Path.DirectorySeparatorChar + relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);

    /// <summary>
    /// The record's save paths (LapisPacker's, a folder's manifest's) as the SDK packs them: <c>{installDir}</c> in
    /// any case becomes <c>{InstallDir}</c>, registry keys take backslashes, and a path's platforms its flags.
    /// </summary>
    public static List<ManifestSavePath> RecordSavePaths(GameRecord record)
        => record.SavePaths
            .Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .OrderBy(p => p.Source, StringComparer.Ordinal).ThenBy(p => p.Path, StringComparer.Ordinal)
            .Select(p => new ManifestSavePath
            {
                Id = DeterministicId(record.Id, p.Type + "|" + p.Path),
                Type = p.Type == GamePathType.Registry ? SavePathType.Registry : SavePathType.File,
                Path = p.Type == GamePathType.Registry
                    ? p.Path.Replace('/', '\\')
                    : System.Text.RegularExpressions.Regex.Replace(p.Path, @"\{installdir\}", "{InstallDir}", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                WorkingDirectory = p.WorkingDirectory ?? "",
                IsRegex = p.IsRegex,
                Platforms = ParsePlatforms(p.Platforms),
            })
            .ToList();

    private static RuntimePlatform ParsePlatforms(string? platforms)
    {
        var result = RuntimePlatform.None;

        foreach (var part in (platforms ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.TryParse<RuntimePlatform>(part, ignoreCase: true, out var platform))
                result |= platform;

        // None would match no runtime in the SDK's filter: no platforms named means every one
        return result == RuntimePlatform.None ? RuntimePlatform.Windows | RuntimePlatform.Linux | RuntimePlatform.macOS : result;
    }

    /// <summary>A stable id for a save path, so archive entries (kept per save path id) match across packs.</summary>
    private static Guid DeterministicId(Guid recordId, string value)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(recordId.ToString("D") + "|" + value));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static ManifestGame? ReadExisting(string folder, Guid id)
    {
        try
        {
            return ManifestHelper.Exists(folder, id) ? ManifestHelper.Read<ManifestGame>(folder, id) : null;
        }
        catch
        {
            return null;
        }
    }

    private static ManifestGame? OtherLauncherManifest(string folder, Guid recordId)
    {
        var metadata = Path.Combine(folder, ".lancommander");

        if (!Directory.Exists(metadata))
            return null;

        foreach (var candidate in Directory.EnumerateDirectories(metadata).OrderBy(d => d, StringComparer.Ordinal))
        {
            if (!Guid.TryParse(Path.GetFileName(candidate), out var id) || id == recordId)
                continue;

            if (ReadExisting(folder, id) is { } manifest)
                return manifest;
        }

        return null;
    }

    private static List<ManifestAction> PackerActions(LapisPackerManifest? packer, string folder, RuntimePlatform platform)
    {
        var actions = new List<ManifestAction>();

        if (packer == null)
            return actions;

        var runnable = packer.Executables
            .Where(e => !string.IsNullOrWhiteSpace(e.Path))
            .Select(e => (Executable: e, Platform: PlatformOf(e.Platform, e.Path)))
            .Where(e => RunsOn(e.Platform, platform) && File.Exists(Path.Combine(folder, e.Executable.Path)))
            // Native programs first, in the manifest's order
            .OrderBy(e => e.Platform.HasFlag(platform) ? 0 : 1)
            .ToList();

        foreach (var (executable, programPlatform) in runnable)
            actions.Add(NewAction(executable.Path, actions.Count, programPlatform));

        return actions;
    }

    private static List<ManifestAction> ProgramActions(string folder, string title, RuntimePlatform platform)
    {
        var titleKey = InstallScanMatcher.NormalizeTitle(title);
        var folderKey = InstallScanMatcher.NormalizeTitle(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));

        var programs = LocalFolderScanner.FindExecutables(folder)
            .Select(path => (Relative: Path.GetRelativePath(folder, path), Platform: PlatformOf(null, path)))
            .Where(p => RunsOn(p.Platform, platform))
            .Select((p, index) =>
            {
                var name = InstallScanMatcher.NormalizeTitle(Path.GetFileNameWithoutExtension(p.Relative));
                var rank = name == titleKey || name == folderKey ? 0 : p.Platform.HasFlag(platform) ? 1 : 2;
                return (p.Relative, p.Platform, Rank: rank, Index: index);
            })
            .OrderBy(p => p.Rank)
            .ThenBy(p => p.Index)
            .ToList();

        return programs.Select((p, i) => NewAction(p.Relative, i, p.Platform)).ToList();
    }

    private static ManifestAction NewAction(string relative, int index, RuntimePlatform platform) => new()
    {
        Id = null,
        Name = Path.GetFileNameWithoutExtension(relative),
        Path = InstallPath(relative),
        Type = index == 0 ? ActionType.Primary : ActionType.Secondary,
        SortOrder = index,
        Platforms = platform,
    };

    /// <summary>A program's platform: as named, else by its extension.</summary>
    private static RuntimePlatform PlatformOf(string? named, string path)
    {
        switch (named?.Trim().ToLowerInvariant())
        {
            case "windows" or "win" or "win32" or "win64":
                return RuntimePlatform.Windows;
            case "linux":
                return RuntimePlatform.Linux;
            case "macos" or "osx" or "mac":
                return RuntimePlatform.macOS;
        }

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".exe" or ".bat" or ".cmd" => RuntimePlatform.Windows,
            ".sh" or ".x86_64" or ".x86" or ".appimage" or "" => RuntimePlatform.Linux,
            _ => RuntimePlatform.None,
        };
    }

    private static ManifestAction Copy(ManifestAction action) => new()
    {
        Id = action.Id,
        Name = action.Name,
        Arguments = action.Arguments,
        Path = action.Path,
        WorkingDirectory = action.WorkingDirectory,
        Type = action.Type,
        SortOrder = action.SortOrder,
        OptionOverrides = action.OptionOverrides,
        Platforms = action.Platforms,
        Variables = action.Variables ?? new Dictionary<string, string>(),
    };
}
