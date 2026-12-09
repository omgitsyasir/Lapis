using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.ConfigPaths;
using LANCommander.Launcher.Custom.Compatibility;
using LANCommander.Launcher.Custom.Library;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.GameInfo;

/// <summary>A path on the Info tab: the path, and a line of what it's for.</summary>
public sealed record InfoPathRow(string Path, string Detail)
{
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>A label and value on the Info tab.</summary>
public sealed record InfoFact(string Label, string Value);

/// <summary>
/// The game page's Info tab: where the game is installed (and its Wine/Proton prefix on Linux), what LapisPacker's
/// <c>lapis_manifest.json</c> says about it, its save paths (the ones cloud saves sync, then LapisPacker's) and
/// its config paths (the server's, which a launcher caches for offline use, then LapisPacker's). Sections with
/// nothing to show are hidden.
/// </summary>
public sealed partial class GameInfoViewModel : ObservableObject
{
    private readonly IServiceProvider? _services;
    private int _generation;

    public GameInfoViewModel(IServiceProvider? services) => _services = services;

    public ObservableCollection<InfoFact> Locations { get; } = new();
    public ObservableCollection<InfoFact> Facts { get; } = new();
    public ObservableCollection<string> SteamFeatures { get; } = new();
    public ObservableCollection<InfoPathRow> SavePaths { get; } = new();
    public ObservableCollection<InfoPathRow> ConfigPaths { get; } = new();
    public ObservableCollection<InfoPathRow> Executables { get; } = new();

    [ObservableProperty]
    private string _generatedBy = "";

    [ObservableProperty]
    private bool _loaded;

    public bool HasLocations => Locations.Count > 0;
    public bool HasFacts => Facts.Count > 0 || SteamFeatures.Count > 0;
    public bool HasSteamFeatures => SteamFeatures.Count > 0;
    public bool HasSavePaths => SavePaths.Count > 0;
    public bool HasConfigPaths => ConfigPaths.Count > 0;
    public bool HasExecutables => Executables.Count > 0;
    public bool IsEmpty => Loaded && !HasLocations && !HasFacts && !HasSavePaths && !HasConfigPaths && !HasExecutables;
    public bool HasGeneratedBy => GeneratedBy.Length > 0;

    public async Task LoadAsync(Guid gameId)
    {
        var generation = Interlocked.Increment(ref _generation);

        if (_services == null || gameId == Guid.Empty)
            return;

        var snapshot = await Task.Run(() => ReadAsync(gameId));

        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _generation)
                return;

            Apply(snapshot);
        });
    }

    private void Apply(Snapshot snapshot)
    {
        Replace(Locations, snapshot.Locations);
        Replace(Facts, snapshot.Facts);
        Replace(SteamFeatures, snapshot.SteamFeatures);
        Replace(SavePaths, snapshot.SavePaths);
        Replace(ConfigPaths, snapshot.ConfigPaths);
        Replace(Executables, snapshot.Executables);
        GeneratedBy = snapshot.GeneratedBy;
        Loaded = true;

        foreach (var name in new[] { nameof(HasLocations), nameof(HasFacts), nameof(HasSteamFeatures), nameof(HasSavePaths),
                     nameof(HasConfigPaths), nameof(HasExecutables), nameof(IsEmpty), nameof(HasGeneratedBy) })
            OnPropertyChanged(name);
    }

    private async Task<Snapshot> ReadAsync(Guid gameId)
    {
        var snapshot = new Snapshot();
        string? installDirectory = null;

        try
        {
            using var scope = _services!.CreateScope();
            var local = await scope.ServiceProvider.GetRequiredService<LANCommander.Launcher.Services.GameService>().GetAsync(gameId);

            if (local is { Installed: true, InstallDirectory: { Length: > 0 } folder })
            {
                installDirectory = folder;
                snapshot.Locations.Add(new InfoFact("Install folder", folder));

                if (!string.IsNullOrWhiteSpace(local.InstalledVersion))
                    snapshot.Locations.Add(new InfoFact("Installed version", local.InstalledVersion!));
            }
        }
        catch
        {
            // Not installed, as far as the tab can tell
        }

        if (installDirectory != null && LapisCompatibility.IsSupported && _services!.GetService<LapisCompatibility>() is { } compatibility)
        {
            try
            {
                snapshot.Locations.Add(new InfoFact("Wine prefix", CompatibilityLaunchPlanner.WinePrefixFor(compatibility.GetCompatDataPath(gameId))));
            }
            catch
            {
                // No prefix root
            }
        }

        // Save paths cloud saves sync, from the install's own manifest
        if (installDirectory != null)
        {
            try
            {
                var manifest = ManifestHelper.Read<SDK.Models.Manifest.Game>(installDirectory, gameId);

                foreach (var path in manifest?.SavePaths ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(path.Path))
                        snapshot.SavePaths.Add(new InfoPathRow(path.Path, Join(TypeLabel(path.Type), PlatformLabel(path.Platforms), path.IsRegex ? "regex" : null, "synced to the cloud")));
                }
            }
            catch
            {
                // No manifest yet
            }
        }

        // The server's config paths, kept for offline use
        foreach (var path in await GetServerConfigPathsAsync(gameId))
            snapshot.ConfigPaths.Add(new InfoPathRow(path.Path, Join(path.Type == "Registry" ? "registry" : null,
                string.IsNullOrWhiteSpace(path.Platforms) || path.Platforms == "None" ? null : path.Platforms,
                path.IsRegex ? "regex" : null, path.Description)));

        if (LapisPackerManifest.TryRead(installDirectory) is { } packer)
        {
            if (packer.AppId is { } appId)
                snapshot.Facts.Add(new InfoFact("Steam AppID", appId.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            if (!string.IsNullOrWhiteSpace(packer.Engine))
                snapshot.Facts.Add(new InfoFact("Engine", packer.Engine!));

            if (packer.Graphics.Count > 0)
                snapshot.Facts.Add(new InfoFact("Graphics API", string.Join(", ", packer.Graphics)));

            if (packer.Platforms.Count > 0)
                snapshot.Facts.Add(new InfoFact("Platforms", string.Join(", ", packer.Platforms)));

            snapshot.SteamFeatures.AddRange(packer.SteamFeatures);

            foreach (var entry in packer.SavePaths)
                AddUnlessListed(snapshot.SavePaths, entry);

            foreach (var entry in packer.ConfigPaths)
                AddUnlessListed(snapshot.ConfigPaths, entry);

            foreach (var executable in packer.Executables)
                snapshot.Executables.Add(new InfoPathRow(executable.Path, Join(executable.Platform, executable.Arch)));

            snapshot.GeneratedBy = Join(packer.GeneratedBy is { } by ? $"From {LapisPackerManifest.FileName}, written by {by}" : $"From {LapisPackerManifest.FileName}",
                packer.GeneratedOn?.ToLocalTime().ToString("g"));
        }

        return snapshot;
    }

    private async Task<IReadOnlyList<GameConfigPathInfo>> GetServerConfigPathsAsync(Guid gameId)
    {
        var store = _services!.GetService<LapisStore>();
        var capabilities = _services.GetService<LapisCapabilityService>();
        var api = _services.GetService<LapisApiClient>();
        var key = $"config-paths:{capabilities?.ServerKey}:{gameId}";

        try
        {
            if (api is { IsOnline: true } && capabilities?.Has(LapisApi.Features.ConfigPaths) == true)
            {
                var result = await api.GetAsync<GameConfigPathsResponse>(LapisApi.Routes.GameConfigPaths(gameId));

                if (result.Succeeded)
                {
                    store?.Set(key, JsonSerializer.Serialize(result.Data!.ConfigPaths, LapisApiClient.Json));
                    return result.Data!.ConfigPaths;
                }
            }

            if (store?.Get(key) is { } cached)
                return JsonSerializer.Deserialize<List<GameConfigPathInfo>>(cached, LapisApiClient.Json) ?? [];
        }
        catch
        {
            // Nothing to show
        }

        return [];
    }

    private static void AddUnlessListed(List<InfoPathRow> rows, LapisPackerFileEntry entry)
    {
        if (rows.Any(r => string.Equals(r.Path, entry.Path, StringComparison.OrdinalIgnoreCase)))
            return;

        var platforms = (entry.Windows, entry.Linux) switch
        {
            (true, true) => "Windows, Linux",
            (true, false) => "Windows",
            (false, true) => "Linux",
            _ => null,
        };

        rows.Add(new InfoPathRow(entry.Path, Join(entry.Registry ? "registry" : null, platforms, entry.Note,
            entry.Sources.Count > 0 ? "found by " + string.Join(", ", entry.Sources) : null)));
    }

    private static string? TypeLabel(SavePathType type) => type == SavePathType.Registry ? "registry" : null;

    private static string? PlatformLabel(RuntimePlatform platforms) => platforms == 0 ? null : platforms.ToString();

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();

        foreach (var item in items)
            target.Add(item);
    }

    private sealed class Snapshot
    {
        public List<InfoFact> Locations { get; } = new();
        public List<InfoFact> Facts { get; } = new();
        public List<string> SteamFeatures { get; } = new();
        public List<InfoPathRow> SavePaths { get; } = new();
        public List<InfoPathRow> ConfigPaths { get; } = new();
        public List<InfoPathRow> Executables { get; } = new();
        public string GeneratedBy { get; set; } = "";
    }
}
