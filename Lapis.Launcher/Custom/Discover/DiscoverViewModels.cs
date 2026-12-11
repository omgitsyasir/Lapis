using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Lapis.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>Which Steam AppIDs are in My Library (records.db's <c>steam:</c> ids and their aliases).</summary>
public sealed class DiscoverLibrary(IServiceProvider services)
{
    public async Task<HashSet<int>> AppIdsAsync()
    {
        var ids = new HashSet<int>();

        if (services.GetService<GameRecordStore>() is not { } store)
            return ids;

        try
        {
            // A record that moved from its Steam id still owns it (records.db keeps the old id as an alias)
            foreach (var record in await store.ListAsync())
                foreach (var canonicalId in record.Aliases.Select(a => a.CanonicalId).Prepend(record.CanonicalId))
                    if (SteamAppId(canonicalId) is { } id)
                        ids.Add(id);
        }
        catch
        {
            // No records: nothing shows as owned
        }

        return ids;
    }

    public async Task<bool> ContainsAsync(int appId)
    {
        if (services.GetService<GameRecordStore>() is not { } store)
            return false;

        try
        {
            return await store.FindByCanonicalIdAsync(CanonicalId(appId)) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The canonical id of a Steam game.</summary>
    public static string CanonicalId(int appId) => GameIdentity.ForSteam(appId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToString();

    public static int? SteamAppId(string? canonicalId)
        => canonicalId != null && canonicalId.StartsWith("steam:", StringComparison.OrdinalIgnoreCase)
           && int.TryParse(canonicalId.AsSpan(6), out var id) && id > 0 ? id : null;
}

/// <summary>A game tile on Discover.</summary>
public sealed partial class DiscoverItemViewModel(DiscoverItem item, bool inLibrary) : ObservableObject
{
    public DiscoverItem Item => item;

    public int AppId => item.AppId;

    public string Name => item.Name;

    public string CoverUrl => item.CoverUrl;

    public string HeaderUrl => item.HeaderUrl;

    [ObservableProperty]
    private bool _inLibrary = inLibrary;
}

public sealed class DiscoverShelfViewModel(string title, IReadOnlyList<DiscoverItemViewModel> items)
{
    public string Title => title;

    public IReadOnlyList<DiscoverItemViewModel> Items => items;
}

/// <summary>Discover: Steam's featured shelves and live search. Opens a game's store page in place.</summary>
public sealed partial class DiscoverViewModel(IServiceProvider services, SteamStore store, DiscoverLibrary library, ILogger<DiscoverViewModel>? logger = null) : ViewModelBase
{
    private CancellationTokenSource? _search;
    private bool _loaded;

    public ObservableCollection<DiscoverShelfViewModel> Shelves { get; } = new();

    public ObservableCollection<DiscoverItemViewModel> Results { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    private string _searchText = "";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _message;

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(HasMessage));

    /// <summary>Loads the shelves the first time Discover is opened (again on Refresh).</summary>
    public async Task LoadAsync(bool force = false)
    {
        if (_loaded && !force)
            return;

        IsLoading = true;
        Message = null;

        try
        {
            var owned = await library.AppIdsAsync();
            var shelves = await store.FeaturedAsync();

            Shelves.Clear();

            foreach (var shelf in shelves)
                Shelves.Add(new DiscoverShelfViewModel(shelf.Title, shelf.Items.Select(i => new DiscoverItemViewModel(i, owned.Contains(i.AppId))).ToList()));

            _loaded = shelves.Count > 0;

            if (shelves.Count == 0)
                Message = "Steam's store couldn't be reached. Check the connection and try Refresh.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync(force: true);

    partial void OnSearchTextChanged(string value)
    {
        _search?.Cancel();
        _search = new CancellationTokenSource();
        _ = SearchAsync(value, _search.Token);
    }

    private async Task SearchAsync(string term, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                Results.Clear();
                return;
            }

            // Typing pauses before a request goes out
            await Task.Delay(300, cancellationToken);

            var owned = await library.AppIdsAsync();
            var found = await store.SearchAsync(term, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
                return;

            Results.Clear();

            foreach (var item in found)
                Results.Add(new DiscoverItemViewModel(item, owned.Contains(item.AppId)));

            Message = found.Count == 0 ? $"Nothing on Steam matches \"{term.Trim()}\"." : null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Discover] Search failed");
        }
    }

    /// <summary>
    /// Opens a game: the library's own page when it's in the library (any record holding <c>steam:{appId}</c>),
    /// else its store page.
    /// </summary>
    [RelayCommand]
    private async Task Open(DiscoverItemViewModel? item)
    {
        if (item == null || services.GetService<INavigationService>() is not { } navigation)
            return;

        if (await RecordLibrary.OpenAsync(services, DiscoverLibrary.CanonicalId(item.AppId)))
            return;

        var detail = ActivatorUtilities.CreateInstance<DiscoverDetailViewModel>(services, item.Item);
        navigation.NavigateTo(detail, initializeAsync: detail.LoadAsync);
    }
}

/// <summary>Where the Source button gets a game from: Steam, or one of the player's external tools.</summary>
public sealed record DiscoverSource(string Key, string Label, ExternalTool? Tool)
{
    public const string SteamKey = "steam";

    public static DiscoverSource Steam { get; } = new(SteamKey, "Steam", null);

    public static DiscoverSource For(ExternalTool tool) => new(tool.Id.ToString("N"), tool.Name, tool);
}

/// <summary>A line of the Lapis Overlay card: a feature, and whether the store page says the game has what it needs.</summary>
public sealed record DiscoverFeatureRow(string Label, bool Supported)
{
    public string Mark => Supported ? "✓" : "–";
}

/// <summary>
/// A game's store page, laid out like Lapis's own game page: <c>appdetails</c>, whether it's in My Library, the
/// Source button (Steam's <c>steam://install</c> or an external tool; the last one picked is kept in lapis.db) and
/// the Lapis Overlay card.
/// </summary>
public sealed partial class DiscoverDetailViewModel : ViewModelBase
{
    public const string SourceKey = "discover:source";

    private readonly IServiceProvider _services;
    private readonly SteamStore _store;
    private readonly DiscoverLibrary _library;
    private readonly ILogger<DiscoverDetailViewModel>? _logger;

    public DiscoverDetailViewModel(IServiceProvider services, SteamStore store, DiscoverLibrary library, DiscoverItem item, ILogger<DiscoverDetailViewModel>? logger = null)
    {
        _services = services;
        _store = store;
        _library = library;
        _logger = logger;
        Item = item;
        _name = item.Name;

        Sources.Add(DiscoverSource.Steam);

        foreach (var tool in services.GetService<ExternalToolStore>()?.Available() ?? [])
            Sources.Add(DiscoverSource.For(tool));

        var remembered = services.GetService<LapisStore>()?.Get(SourceKey);
        _selectedSource = Sources.FirstOrDefault(s => s.Key == remembered) ?? Sources[0];
    }

    public DiscoverItem Item { get; }

    public int AppId => Item.AppId;

    public string AppIdText => AppId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string CoverUrl => Item.CoverUrl;

    public string HeaderUrl => Item.HeaderUrl;

    public string HeroUrl => Item.HeroUrl;

    public string LogoUrl => Item.LogoUrl;

    public ObservableCollection<string> Screenshots { get; } = new();

    public ObservableCollection<DiscoverSource> Sources { get; } = new();

    public ObservableCollection<DiscoverFeatureRow> Features { get; } = new();

    public ObservableCollection<string> CompatibilityNotices { get; } = new();

    public bool HasManySources => Sources.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceLabel))]
    private DiscoverSource _selectedSource;

    public string SourceLabel => SelectedSource.Tool == null ? "Install with Steam" : $"Get with {SelectedSource.Label}";

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _shortDescription = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string? _minimumRequirements;
    [ObservableProperty] private string? _recommendedRequirements;
    [ObservableProperty] private string? _developers;
    [ObservableProperty] private string? _publishers;
    [ObservableProperty] private string? _releaseDate;
    [ObservableProperty] private string? _genres;
    [ObservableProperty] private bool _inLibrary;
    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _hasCompatibility;
    [ObservableProperty] private bool _isOverlayReady;
    [ObservableProperty] private string? _statusMessage;

    public bool HasRequirements => MinimumRequirements != null || RecommendedRequirements != null;

    public bool HasScreenshots => Screenshots.Count > 0;

    public string OverlayStatus => IsOverlayReady ? "OVERLAY READY" : "CHECK FIRST";

    partial void OnIsOverlayReadyChanged(bool value) => OnPropertyChanged(nameof(OverlayStatus));

    partial void OnMinimumRequirementsChanged(string? value) => OnPropertyChanged(nameof(HasRequirements));

    partial void OnRecommendedRequirementsChanged(string? value) => OnPropertyChanged(nameof(HasRequirements));

    partial void OnSelectedSourceChanged(DiscoverSource value)
    {
        try
        {
            _services.GetService<LapisStore>()?.Set(SourceKey, value.Key);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Discover] The chosen source couldn't be kept");
        }
    }

    public async Task LoadAsync()
    {
        try
        {
            InLibrary = await _library.ContainsAsync(AppId);

            if (await _store.DetailsAsync(AppId) is not { } details)
            {
                StatusMessage = "Steam didn't return this game's details.";
                return;
            }

            Apply(details);
        }
        finally
        {
            IsLoading = false;
        }
    }

    internal void Apply(DiscoverAppDetails details)
    {
        Name = details.Name;
        ShortDescription = details.ShortDescription;
        Description = details.Description;
        MinimumRequirements = details.MinimumRequirements;
        RecommendedRequirements = details.RecommendedRequirements;
        Developers = Join(details.Developers);
        Publishers = Join(details.Publishers);
        Genres = Join(details.Genres);
        ReleaseDate = details.ReleaseDate;

        Screenshots.Clear();

        foreach (var shot in details.Screenshots.Take(12))
            Screenshots.Add(shot);

        OnPropertyChanged(nameof(HasScreenshots));

        var compatibility = details.Compatibility;

        Features.Clear();
        Features.Add(new DiscoverFeatureRow("Lapis Achievements", compatibility.Achievements));
        Features.Add(new DiscoverFeatureRow("Lapis Multiplayer / Co-op", compatibility.Multiplayer));
        Features.Add(new DiscoverFeatureRow("Controller Remapping", compatibility.Controller));
        Features.Add(new DiscoverFeatureRow("Local Save Sync", compatibility.CloudSaves));

        CompatibilityNotices.Clear();

        foreach (var notice in compatibility.Notices)
            CompatibilityNotices.Add(notice);

        IsOverlayReady = compatibility.IsReady;
        HasCompatibility = true;

        static string? Join(IReadOnlyList<string> values) => values.Count > 0 ? string.Join(", ", values) : null;
    }

    [RelayCommand]
    private void Back() => _services.GetService<INavigationService>()?.GoBack();

    /// <summary>The game's page in My Library (shown in place of Source once it's there).</summary>
    [RelayCommand]
    private async Task OpenInLibrary()
    {
        if (!await RecordLibrary.OpenAsync(_services, DiscoverLibrary.CanonicalId(AppId)))
            StatusMessage = "This game isn't in My Library yet.";
    }

    [RelayCommand]
    private void SelectSource(DiscoverSource? source)
    {
        if (source != null)
            SelectedSource = source;
    }

    /// <summary>The Source button: Steam, or the chosen external tool.</summary>
    [RelayCommand]
    private void Get()
    {
        if (SelectedSource.Tool is { } tool)
            RunTool(tool);
        else
            InstallWithSteam();
    }

    /// <summary>Hands the game to the Steam client (<c>steam://install/{appId}</c>).</summary>
    private void InstallWithSteam()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"steam://install/{AppId}") { UseShellExecute = true });
            StatusMessage = "Sent to Steam. Once it's installed, Lapis finds it when its folder is one of your library folders.";
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Discover] Steam couldn't be opened");
            StatusMessage = "Steam couldn't be opened. Is it installed?";
        }
    }

    [RelayCommand]
    private void OpenStorePage()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"https://store.steampowered.com/app/{AppId}/") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[Discover] The store page couldn't be opened");
        }
    }

    private void RunTool(ExternalTool tool)
    {
        if (_services.GetService<ExternalToolRunner>() is not { } runner)
        {
            StatusMessage = $"{tool.Name} can't be run here.";
            return;
        }

        try
        {
            var installDirectories = _services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories;
            var run = runner.Start(tool, runner.ContextFor(AppId, Name, installDirectories));

            // Its artwork is saved now, so the game shows with it in My Library however long the tool takes
            if (_services.GetService<RecordArtwork>() is { } artwork)
                _ = artwork.CacheSteamAsync(AppId, Item);
            StatusMessage = $"{tool.Name} is running; follow it in Downloads. The game shows in My Library once it's in {run.Context.InstallDir}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"{tool.Name} couldn't start: {ex.Message}";
        }
    }
}
