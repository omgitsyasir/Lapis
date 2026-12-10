using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
            foreach (var record in await store.ListAsync())
                if (SteamAppId(record.CanonicalId) is { } id)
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
            return await store.FindByCanonicalIdAsync($"steam:{appId}") != null;
        }
        catch
        {
            return false;
        }
    }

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

    public string? Price => item.Price;

    public bool HasDiscount => item.DiscountPercent > 0;

    public string DiscountText => $"-{item.DiscountPercent}%";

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

    [RelayCommand]
    private void Open(DiscoverItemViewModel? item)
    {
        if (item == null || services.GetService<INavigationService>() is not { } navigation)
            return;

        var detail = ActivatorUtilities.CreateInstance<DiscoverDetailViewModel>(services, item.Item);
        navigation.NavigateTo(detail, initializeAsync: detail.LoadAsync);
    }
}

/// <summary>An external tool's button on a store page.</summary>
public sealed class DiscoverToolViewModel(ExternalTool tool, IAsyncRelayCommand<ExternalTool> run)
{
    public ExternalTool Tool => tool;

    public string Label => tool.Name;

    public IAsyncRelayCommand<ExternalTool> RunCommand => run;
}

/// <summary>A game's store page: <c>appdetails</c>, whether it's in My Library, Install with Steam and the external tools.</summary>
public sealed partial class DiscoverDetailViewModel : ViewModelBase
{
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
        Name = item.Name;
        Price = item.Price;
        HeroUrl = SteamArt.Hero(item.AppId);

        foreach (var tool in services.GetService<ExternalToolStore>()?.Available() ?? [])
            Tools.Add(new DiscoverToolViewModel(tool, RunToolCommand));
    }

    public DiscoverItem Item { get; }

    public int AppId => Item.AppId;

    public string CoverUrl => Item.CoverUrl;

    public string HeaderUrl => Item.HeaderUrl;

    public string HeroUrl { get; }

    public ObservableCollection<string> Screenshots { get; } = new();

    public ObservableCollection<DiscoverToolViewModel> Tools { get; } = new();

    public bool HasTools => Tools.Count > 0;

    [ObservableProperty] private string _name;
    [ObservableProperty] private string? _price;
    [ObservableProperty] private string _shortDescription = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string? _minimumRequirements;
    [ObservableProperty] private string? _recommendedRequirements;
    [ObservableProperty] private string? _facts;
    [ObservableProperty] private bool _inLibrary;
    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string? _statusMessage;

    public bool HasRequirements => MinimumRequirements != null || RecommendedRequirements != null;

    partial void OnMinimumRequirementsChanged(string? value) => OnPropertyChanged(nameof(HasRequirements));

    partial void OnRecommendedRequirementsChanged(string? value) => OnPropertyChanged(nameof(HasRequirements));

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
        Price = details.Price ?? Price;
        ShortDescription = details.ShortDescription;
        Description = details.Description;
        MinimumRequirements = details.MinimumRequirements;
        RecommendedRequirements = details.RecommendedRequirements;

        Screenshots.Clear();

        foreach (var shot in details.Screenshots.Take(12))
            Screenshots.Add(shot);

        var facts = new List<string>();

        if (details.Developers.Count > 0)
            facts.Add($"Developer: {string.Join(", ", details.Developers)}");

        if (details.Publishers.Count > 0)
            facts.Add($"Publisher: {string.Join(", ", details.Publishers)}");

        if (details.ReleaseDate is { } release)
            facts.Add($"Released: {release}");

        if (details.Genres.Count > 0)
            facts.Add($"Genres: {string.Join(", ", details.Genres)}");

        Facts = facts.Count > 0 ? string.Join("\n", facts) : null;
    }

    [RelayCommand]
    private void Back() => _services.GetService<INavigationService>()?.GoBack();

    /// <summary>Hands the game to the Steam client (<c>steam://install/{appId}</c>).</summary>
    [RelayCommand]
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

    [RelayCommand]
    private Task RunTool(ExternalTool? tool)
    {
        if (tool == null || _services.GetService<ExternalToolRunner>() is not { } runner)
            return Task.CompletedTask;

        try
        {
            var installDirectories = _services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories;
            var run = runner.Start(tool, runner.ContextFor(AppId, Name, installDirectories));
            StatusMessage = $"{tool.Name} is running; follow it in Downloads. The game shows in My Library once it's in {run.Context.InstallDir}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"{tool.Name} couldn't start: {ex.Message}";
        }

        return Task.CompletedTask;
    }
}
