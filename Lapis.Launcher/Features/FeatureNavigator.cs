using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Discover;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.Depot;
using Lapis.Launcher.Features.Catalog;
using Lapis.Launcher.Features.GameDetail;
using Lapis.Launcher.Features.Transfers;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Features;

/// <summary>
/// The launcher's <see cref="IFeatureNavigator"/>: one cached <see cref="CatalogViewModel"/> per mode, the
/// <see cref="TransfersViewModel"/>, and the single game page. A key with a record opens that record; one without
/// opens a game built from the discover providers (their details and the sources that could deliver it), so a
/// click on any card, link or tray item ends on the same page.
/// </summary>
public sealed class FeatureNavigator : IFeatureNavigator
{
    private readonly IServiceProvider _services;
    private readonly INavigationService _navigation;
    private readonly Action<string?> _openSettings;
    private readonly Dictionary<CatalogMode, CatalogViewModel> _catalogs = [];
    private TransfersViewModel? _transfers;
    private GameDetailPageViewModel? _game;
    private FeatureNav _from = FeatureNav.Library;

    public FeatureNavigator(IServiceProvider services, INavigationService navigation, Action<string?> openSettings)
    {
        _services = services;
        _navigation = navigation;
        _openSettings = openSettings;
    }

    /// <summary>The server's install queue (the engine behind server downloads), shown on the Downloads page as cards.</summary>
    public DownloadQueueViewModel? ServerQueue { get; set; }

    /// <summary>The game page on screen.</summary>
    public GameDetailPageViewModel? CurrentGame => _game;

    public async Task OpenGameAsync(CatalogKey key, string? title = null, string? posterUrl = null)
    {
        var catalog = _services.GetService<ICatalogService>();

        if (catalog == null)
            return;

        var entity = await catalog.ResolveAsync(key) ?? await BuildTransientAsync(key, title, posterUrl);
        Show(entity, catalog);
    }

    public async Task OpenGameAsync(Guid id)
    {
        var catalog = _services.GetService<ICatalogService>();

        if (catalog == null)
            return;

        var entity = await catalog.GetAsync(id);

        // A server game's id: the record bound to it
        if (entity == null)
            entity = await catalog.FindBySourceAsync("lapis-server", "", id.ToString("D").ToLowerInvariant());

        if (entity == null)
        {
            _services.GetService<ILogger<FeatureNavigator>>()?.LogWarning("No game for {Id}", id);
            return;
        }

        Show(entity, catalog);
    }

    public void OpenLibrary() => ShowCatalog(CatalogMode.Library);

    public void OpenDiscover() => ShowCatalog(CatalogMode.Discover);

    public void OpenDepot() => ShowCatalog(CatalogMode.Depot);

    public void OpenPeers() => ShowCatalog(CatalogMode.Peers);

    public void OpenDownloads()
    {
        var page = _transfers ??= CreateTransfers();
        _from = FeatureNav.Downloads;
        _navigation.NavigateTo(page, clearHistory: true, initializeAsync: () => page.LoadAsync());
    }

    public void OpenSettings(string? section = null) => _openSettings(section);

    private void ShowCatalog(CatalogMode mode)
    {
        if (!_catalogs.TryGetValue(mode, out var page))
        {
            page = new CatalogViewModel(mode, _services.GetRequiredService<ICatalogService>(), _services.GetServices<IDiscoverProvider>(),
                _services.GetService<IP2PService>(), _services.GetService<ICapabilityContextSource>(), () => this);
            _catalogs[mode] = page;

            if (mode == CatalogMode.Library)
                Custom.Library.RecordLibrary.Follow(page, _services);
        }

        _from = page.Nav;
        _navigation.NavigateTo(page, clearHistory: true, initializeAsync: () => page.LoadAsync());
    }

    private void Show(GameEntity entity, ICatalogService catalog)
    {
        var page = new GameDetailPageViewModel(entity, catalog, _services.GetRequiredService<IGameActions>(), _from);
        var previous = _game;
        _game = page;

        // Replacing a game page with another keeps Back going to where the first was opened from
        _navigation.NavigateTo(page, replaceCurrent: previous != null && ReferenceEquals(_navigation.CurrentView, previous));
        previous?.Dispose();
    }

    private TransfersViewModel CreateTransfers()
    {
        var feeds = new List<IExternalTransferFeed>();

        if (ServerQueue is { } queue)
            feeds.Add(new ServerTransferFeed(queue, async (id, title) => await OpenGameAsync(id)));

        return new TransfersViewModel(_services.GetService<TransferManager>(), _services.GetService<IP2PService>(), feeds,
            () => _services.GetService<Custom.Library.LocalLibrarySettings>()?.InstallDirectory(_services.GetService<Lapis.SDK.Abstractions.ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories) ?? "", folder =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
                }
                catch (Exception)
                {
                    // Nothing to open
                }

                return Task.CompletedTask;
            });
    }

    /// <summary>A game no record holds yet, from what the providers know and the tools that could deliver it.</summary>
    private async Task<GameEntity> BuildTransientAsync(CatalogKey key, string? title, string? posterUrl)
    {
        DiscoverDetails? details = null;

        foreach (var provider in _services.GetServices<IDiscoverProvider>())
        {
            try
            {
                details = await provider.GetDetailsAsync(key);
            }
            catch (Exception ex)
            {
                _services.GetService<ILogger<FeatureNavigator>>()?.LogDebug(ex, "{Provider} had no details for {Key}", provider.Key, key);
            }

            if (details != null)
                break;
        }

        var images = new List<ArtworkImage>(details?.Artwork ?? []);

        if (images.All(i => i.Kind != ArtworkKind.Poster) && posterUrl != null)
            images.Add(new ArtworkImage(ArtworkKind.Poster, null, posterUrl));

        var sources = new List<GameSource>();
        var appId = key.TryGetSteamAppId(out var id) ? id.ToString() : key.ToString();

        foreach (var tool in _services.GetService<IExternalToolSource>()?.Available() ?? [])
            sources.Add(new GameSource(GameSourceKind.Depot, "depot", tool.Id.ToString("N"), appId, tool.Name));

        sources.Add(new GameSource(GameSourceKind.Discover, "steam", "steam", appId, "Steam"));

        return new GameEntity
        {
            CatalogKey = key,
            Title = details?.Title ?? title ?? key.ToString(),
            State = sources.Any(s => s.Kind == GameSourceKind.Depot) ? GameState.Available : GameState.Catalog,
            Sources = sources,
            Metadata = details?.Metadata ?? GameMetadata.Empty,
            Artwork = new ArtworkSet { Images = images },
        };
    }
}
