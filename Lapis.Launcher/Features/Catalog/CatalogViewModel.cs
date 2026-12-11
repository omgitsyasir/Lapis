using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Discover;
using Lapis.Launcher.Core.P2P;

namespace Lapis.Launcher.Features.Catalog;

public enum CatalogMode
{
    /// <summary>The player's games, wherever they came from.</summary>
    Library,

    /// <summary>Providers' catalogs (Steam's charts and search).</summary>
    Discover,

    /// <summary>The games a configured Lapis Server can deliver. Only offered when a server is added.</summary>
    Depot,

    /// <summary>Games the player's paired devices share, and what this device shares.</summary>
    Peers,
}

/// <summary>
/// The Catalog browser archetype: one page for Library, Discover, a server's Depot and peer shares. A hero
/// carousel, genre pills, search and shelves of uniform 2:3 poster cards; every card opens through
/// <see cref="IFeatureNavigator"/>, so a game with a record always opens its own page. Binds only to Core.
/// </summary>
public sealed partial class CatalogViewModel : FeaturePageViewModel
{
    public const int MaxHeroes = 5;

    private readonly ICatalogService _catalog;
    private readonly IReadOnlyList<IDiscoverProvider> _providers;
    private readonly IP2PService? _p2p;
    private readonly ICapabilityContextSource? _context;
    private readonly Func<IFeatureNavigator?> _navigator;
    private CancellationTokenSource? _search;
    private IReadOnlyList<CatalogShelfViewModel> _allShelves = [];

    public CatalogViewModel(
        CatalogMode mode,
        ICatalogService catalog,
        IEnumerable<IDiscoverProvider> providers,
        IP2PService? p2p,
        ICapabilityContextSource? context,
        Func<IFeatureNavigator?> navigator)
    {
        Mode = mode;
        _catalog = catalog;
        _providers = providers.ToList();
        _p2p = p2p;
        _context = context;
        _navigator = navigator;
    }

    public CatalogMode Mode { get; }

    public override string PageTitle => Mode switch
    {
        CatalogMode.Library => "My Library",
        CatalogMode.Discover => "Discover",
        CatalogMode.Depot => "Depot",
        _ => "Shared Games",
    };

    public override FeatureNav Nav => Mode switch
    {
        CatalogMode.Library => FeatureNav.Library,
        CatalogMode.Discover => FeatureNav.Discover,
        CatalogMode.Depot => FeatureNav.Depot,
        _ => FeatureNav.Peers,
    };

    public string Kicker => Mode switch
    {
        CatalogMode.Library => "ON THIS COMPUTER AND YOUR SOURCES",
        CatalogMode.Discover => "GAMES TO GET",
        CatalogMode.Depot => "FROM YOUR LAPIS SERVER",
        _ => "FROM YOUR PAIRED DEVICES",
    };

    public string SearchWatermark => Mode == CatalogMode.Discover ? "Search games…" : "Search this page…";

    public ObservableCollection<CatalogCardViewModel> Heroes { get; } = [];

    public ObservableCollection<string> Genres { get; } = [];

    public ObservableCollection<CatalogShelfViewModel> Shelves { get; } = [];

    public ObservableCollection<CatalogCardViewModel> Results { get; } = [];

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private string? _activeGenre;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? _message;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hero))]
    private int _heroIndex;

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool IsDepotMode => Mode == CatalogMode.Depot;

    public CatalogCardViewModel? Hero => Heroes.Count == 0 ? null : Heroes[Math.Clamp(HeroIndex, 0, Heroes.Count - 1)];

    public bool HasHeroes => Heroes.Count > 0;

    public bool HasGenres => Genres.Count > 0;

    public bool IsFiltering => !string.IsNullOrWhiteSpace(SearchText) || ActiveGenre != null;

    public bool IsEmpty => !IsLoading && Shelves.Count == 0 && Results.Count == 0;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IsLoading = true;
        Message = null;

        try
        {
            var owned = await OwnedAsync(cancellationToken);
            var shelves = Mode switch
            {
                CatalogMode.Library => LibraryShelves(owned),
                CatalogMode.Depot => DepotShelves(owned),
                CatalogMode.Peers => await PeerShelvesAsync(owned, cancellationToken),
                _ => await DiscoverShelvesAsync(owned, cancellationToken),
            };

            _allShelves = shelves;
            Apply(owned.SelectMany(g => new[] { CatalogCardViewModel.From(g) }).ToList());
            BuildGenres(owned);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A provider failing is a message and a retry, never an exception into the view
            Message = $"{PageTitle} couldn't be loaded: {ex.Message}";
            _allShelves = [];
            Apply([]);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    [RelayCommand]
    private async Task Open(CatalogCardViewModel? card)
    {
        if (card == null || _navigator() is not { } navigator)
            return;

        if (card.RecordId is { } id)
            await navigator.OpenGameAsync(id);
        else
            await navigator.OpenGameAsync(card.Key, card.Title, card.PosterUrl);
    }

    [RelayCommand]
    private void ToggleGenre(string? genre)
    {
        ActiveGenre = string.Equals(ActiveGenre, genre, StringComparison.OrdinalIgnoreCase) ? null : genre;
    }

    [RelayCommand]
    private void NextHero() => HeroIndex = Heroes.Count == 0 ? 0 : (HeroIndex + 1) % Heroes.Count;

    [RelayCommand]
    private void PreviousHero() => HeroIndex = Heroes.Count == 0 ? 0 : (HeroIndex - 1 + Heroes.Count) % Heroes.Count;

    partial void OnActiveGenreChanged(string? value) => Apply(null);

    partial void OnSearchTextChanged(string value) => _ = SearchAsync(value);

    // ----- Filtering -----

    private IReadOnlyList<CatalogCardViewModel> _ownedCards = [];

    private void Apply(IReadOnlyList<CatalogCardViewModel>? owned)
    {
        if (owned != null)
            _ownedCards = owned;

        var genre = ActiveGenre;
        var term = SearchText.Trim();
        var searching = term.Length > 0;
        Shelves.Clear();
        Results.Clear();

        if (searching && Mode != CatalogMode.Discover)
        {
            foreach (var card in _allShelves.SelectMany(s => s.Items).DistinctBy(c => c.Key).Where(c => Matches(c, term, genre)))
                Results.Add(card);
        }
        else if (!searching)
        {
            foreach (var shelf in _allShelves)
            {
                var items = genre == null ? shelf.Items : shelf.Items.Where(c => Matches(c, null, genre)).ToList();

                if (items.Count > 0)
                    Shelves.Add(shelf with { Items = items });
            }
        }

        RebuildHeroes();
        OnPropertyChanged(nameof(IsFiltering));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasHeroes));
        OnPropertyChanged(nameof(IsSearching));
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    private static bool Matches(CatalogCardViewModel card, string? term, string? genre)
        => (term == null || card.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
           && (genre == null || card.Genres.Contains(genre, StringComparer.OrdinalIgnoreCase));

    private void RebuildHeroes()
    {
        Heroes.Clear();

        if (IsSearching || ActiveGenre != null)
        {
            HeroIndex = 0;
            OnPropertyChanged(nameof(Hero));
            return;
        }

        foreach (var card in _allShelves.SelectMany(s => s.Items).DistinctBy(c => c.Key).Where(c => !string.IsNullOrEmpty(c.HeroUrl)).Take(MaxHeroes))
            Heroes.Add(card);

        HeroIndex = 0;
        OnPropertyChanged(nameof(Hero));
    }

    private void BuildGenres(IReadOnlyList<GameEntity> owned)
    {
        Genres.Clear();

        foreach (var genre in owned.SelectMany(g => g.Metadata.Genres).GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Take(12).Select(g => g.Key))
            Genres.Add(genre);

        OnPropertyChanged(nameof(HasGenres));
    }

    // ----- Search (Discover asks its providers; the other pages filter what they hold) -----

    private async Task SearchAsync(string text)
    {
        _search?.Cancel();

        if (Mode != CatalogMode.Discover)
        {
            Apply(null);
            return;
        }

        var term = text.Trim();

        if (term.Length < 2)
        {
            Apply(null);
            return;
        }

        var cts = _search = new CancellationTokenSource();

        try
        {
            await Task.Delay(300, cts.Token);
            IsLoading = true;
            var owned = await OwnedAsync(cts.Token);
            var found = new List<CatalogCardViewModel>();

            foreach (var provider in _providers)
                foreach (var item in await SafeAsync(() => provider.SearchAsync(term, cts.Token)))
                    found.Add(CatalogCardViewModel.From(item, Find(owned, item.Key)));

            cts.Token.ThrowIfCancellationRequested();
            Shelves.Clear();
            Results.Clear();

            foreach (var card in found.DistinctBy(c => c.Key))
                Results.Add(card);

            Heroes.Clear();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsSearching));
            OnPropertyChanged(nameof(HasHeroes));
        }
        catch (OperationCanceledException)
        {
            // A newer search replaced this one
        }
        finally
        {
            if (ReferenceEquals(_search, cts))
                IsLoading = false;
        }
    }

    // ----- Shelves per mode -----

    private async Task<IReadOnlyList<GameEntity>> OwnedAsync(CancellationToken ct)
        => (await _catalog.ListAsync(ct)).Where(g => !g.Hidden).ToList();

    private static GameEntity? Find(IReadOnlyList<GameEntity> owned, CatalogKey key)
        => owned.FirstOrDefault(g => g.CatalogKey == key);

    private static IReadOnlyList<CatalogShelfViewModel> LibraryShelves(IReadOnlyList<GameEntity> owned)
    {
        var shelves = new List<CatalogShelfViewModel>();

        Add(shelves, "Continue Playing", owned.Where(g => g.State is GameState.Installed or GameState.Staged && g.Play.LastPlayedOn != null).OrderByDescending(g => g.Play.LastPlayedOn).Take(12));
        Add(shelves, "Downloading", owned.Where(g => g.State.IsTransferring()));
        Add(shelves, "Needs Attention", owned.Where(g => g.State is GameState.Staged or GameState.Broken));
        Add(shelves, "Ready to Play", owned.Where(g => g.State is GameState.Installed or GameState.Running));
        Add(shelves, "Available to Install", owned.Where(g => g.State is GameState.Available or GameState.Catalog));
        return shelves;
    }

    private IReadOnlyList<CatalogShelfViewModel> DepotShelves(IReadOnlyList<GameEntity> owned)
    {
        var connectivity = _context?.Current.Connectivity;

        if (connectivity is not { HasServer: true })
            return [];

        var fromServer = owned.Where(g => g.ServerSource(connectivity.ServerKey) != null).ToList();
        var shelves = new List<CatalogShelfViewModel>();

        Add(shelves, "Ready to Install", fromServer.Where(g => g.State is GameState.Available or GameState.Catalog));
        Add(shelves, "Installing", fromServer.Where(g => g.State.IsTransferring()));
        Add(shelves, "Installed", fromServer.Where(g => g.State.HasFiles()));
        return shelves;
    }

    private async Task<IReadOnlyList<CatalogShelfViewModel>> PeerShelvesAsync(IReadOnlyList<GameEntity> owned, CancellationToken ct)
    {
        var shelves = new List<CatalogShelfViewModel>();
        var fromPeers = owned.Where(g => g.HasSource(GameSourceKind.Peer)).ToList();

        Add(shelves, "Shared With You", fromPeers.Where(g => g.State is GameState.Available or GameState.Catalog));
        Add(shelves, "Downloading From Peers", fromPeers.Where(g => g.State.IsTransferring()));
        Add(shelves, "Installed From Peers", fromPeers.Where(g => g.State.HasFiles()));

        if (_p2p is { Status: P2PStatus.Running })
        {
            var mine = (await SafeAsync(() => _p2p.ListSharesAsync(null, ct)))
                .Select(s => CatalogKey.TryParse(s.CatalogKey, out var key) ? (Share: s, Key: key) : default)
                .Where(x => x.Share != null)
                .Select(x => Find(owned, x.Key) is { } game ? CatalogCardViewModel.From(game) : new CatalogCardViewModel(x.Key, x.Share.Title))
                .ToList();

            if (mine.Count > 0)
                shelves.Add(new CatalogShelfViewModel("Shared By You", mine));
        }

        return shelves;
    }

    private async Task<IReadOnlyList<CatalogShelfViewModel>> DiscoverShelvesAsync(IReadOnlyList<GameEntity> owned, CancellationToken ct)
    {
        var shelves = new List<CatalogShelfViewModel>();

        foreach (var provider in _providers)
            foreach (var shelf in await SafeAsync(() => provider.GetShelvesAsync(ct)))
            {
                var cards = shelf.Items.Select(i => CatalogCardViewModel.From(i, Find(owned, i.Key))).ToList();

                if (cards.Count > 0)
                    shelves.Add(new CatalogShelfViewModel(shelf.Title, cards));
            }

        if (_providers.Count == 0)
            Message = "No catalog is installed. Add a Discover source in Settings → Sources & Extensions.";
        else if (shelves.Count == 0)
            Message = "Nothing came back. Check your connection and refresh.";

        return shelves;
    }

    private static void Add(List<CatalogShelfViewModel> shelves, string title, IEnumerable<GameEntity> games)
    {
        var cards = games.Select(CatalogCardViewModel.From).ToList();

        if (cards.Count > 0)
            shelves.Add(new CatalogShelfViewModel(title, cards));
    }

    /// <summary>A driver failing gives an empty result: the page says nothing is there, never throws.</summary>
    private static async Task<IReadOnlyList<T>> SafeAsync<T>(Func<Task<IReadOnlyList<T>>> call)
    {
        try
        {
            return await call();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>What the empty page says, by mode and what's reachable.</summary>
    public string EmptyText => Mode switch
    {
        CatalogMode.Library => "Nothing here yet. Add a folder in Settings → General & Library, get a game from Discover, or connect a server or peer.",
        CatalogMode.Depot => _context?.Current.Connectivity.HasServer == true
            ? "Your server has no games for you yet."
            : "Add a Lapis Server in Settings → Server & Cloud Sync to browse its games here.",
        CatalogMode.Peers => _p2p is { Status: P2PStatus.Running }
            ? "No games are shared with you yet. Ask a paired device to share one."
            : "Peer-to-peer isn't running. Pair a device in Settings → P2P Mesh & Peers.",
        _ => Message ?? "Nothing to show.",
    };
}
