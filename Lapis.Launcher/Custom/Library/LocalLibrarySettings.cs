using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// What the local folder provider looks at beyond the launcher's install directories, in <c>lapis.db</c>
/// (<c>library:local</c>): extra library folders whose sub-folders are scanned, plain game folders the player
/// confirmed (<see cref="LocalFolderKind.Plain"/>), and folders they told it to ignore.
/// </summary>
public sealed class LocalLibrarySettings(LapisStore store, ILogger<LocalLibrarySettings>? logger = null)
{
    private const string Key = "library:local";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();

    /// <summary>Raised after a change; on the changing thread.</summary>
    public event System.Action? Changed;

    public LocalLibraryState Current
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return store.Get(Key) is { } json ? JsonSerializer.Deserialize<LocalLibraryState>(json, Json) ?? new() : new();
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "[Library] The local library settings couldn't be read; starting from none");
                    return new();
                }
            }
        }
    }

    public void AddRoot(string folder) => Update(s => s with { ExtraRoots = With(s.ExtraRoots, folder) });

    public void RemoveRoot(string folder) => Update(s => s with { ExtraRoots = Without(s.ExtraRoots, folder) });

    /// <summary>Confirms a plain folder as a game (and stops ignoring it).</summary>
    public void Include(string folder) => Update(s => s with { IncludedFolders = With(s.IncludedFolders, folder), IgnoredFolders = Without(s.IgnoredFolders, folder) });

    /// <summary>Stops a folder showing as a game or a candidate.</summary>
    public void Ignore(string folder) => Update(s => s with { IgnoredFolders = With(s.IgnoredFolders, folder), IncludedFolders = Without(s.IncludedFolders, folder) });

    /// <summary>
    /// Records a folder a source put a game into (an external tool from Discover): it's a game (confirmed, not
    /// ignored) with <paramref name="canonicalId"/> and <paramref name="title"/>, whatever the folder holds.
    /// </summary>
    public void Acquired(string folder, string canonicalId, string title)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        Update(s => s with
        {
            IncludedFolders = With(s.IncludedFolders, full),
            IgnoredFolders = Without(s.IgnoredFolders, full),
            Acquisitions = s.Acquisitions.Where(a => !LocalFolderScanner.SameFolder(a.Folder, full)).Append(new LocalFolderAcquisition(full, canonicalId, title)).ToList(),
        });
    }

    public void Unignore(string folder) => Update(s => s with { IgnoredFolders = Without(s.IgnoredFolders, folder) });

    /// <summary>Sets (or, empty, clears) the folder new games are installed into. It's scanned like the others.</summary>
    public void SetDefaultInstallDirectory(string? folder)
        => Update(s => s with
        {
            DefaultInstallDirectory = string.IsNullOrWhiteSpace(folder) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim())),
        });

    /// <summary>
    /// Where new games go: the chosen folder, else the first install directory of the settings, else
    /// <c>Games</c> beside the data folder's drive root. Never null.
    /// </summary>
    public string InstallDirectory(IReadOnlyList<string>? installDirectories)
        => Current.DefaultInstallDirectory is { Length: > 0 } chosen ? chosen
            : installDirectories?.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) is { } first ? first
            : Path.Combine(Path.GetPathRoot(Lapis.SDK.AppPaths.GetConfigDirectory()) ?? "", "Games");

    private void Update(Func<LocalLibraryState, LocalLibraryState> change)
    {
        lock (_gate)
        {
            var next = change(Current);
            store.Set(Key, JsonSerializer.Serialize(next, Json));
        }

        Changed?.Invoke();
    }

    private static IReadOnlyList<string> With(IReadOnlyList<string> list, string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        return list.Any(f => LocalFolderScanner.SameFolder(f, full)) ? list : list.Append(full).ToList();
    }

    private static IReadOnlyList<string> Without(IReadOnlyList<string> list, string folder)
        => list.Where(f => !LocalFolderScanner.SameFolder(f, folder)).ToList();
}

public sealed record LocalLibraryState
{
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];
    public IReadOnlyList<string> IncludedFolders { get; init; } = [];
    public IReadOnlyList<string> IgnoredFolders { get; init; } = [];

    /// <summary>The folder new games are installed into (Discover, external tools); null for the default.</summary>
    public string? DefaultInstallDirectory { get; init; }

    /// <summary>Folders a source put a game into, with the identity and title the source knew it by.</summary>
    public IReadOnlyList<LocalFolderAcquisition> Acquisitions { get; init; } = [];

    /// <summary>What a source said about <paramref name="folder"/>, if it put a game there.</summary>
    public LocalFolderAcquisition? AcquisitionOf(string folder)
        => Acquisitions.LastOrDefault(a => LocalFolderScanner.SameFolder(a.Folder, folder));
}

/// <summary>A folder a source (an external tool run from Discover) put a game into: its canonical id and title.</summary>
public sealed record LocalFolderAcquisition(string Folder, string CanonicalId, string Title);
