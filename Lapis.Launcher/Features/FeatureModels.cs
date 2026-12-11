using System;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.ViewModels;

namespace Lapis.Launcher.Features;

/// <summary>Which nav rail entry a Phase 4 page lights.</summary>
public enum FeatureNav
{
    None,
    Library,
    Discover,
    Depot,
    Peers,
    Downloads,
    Settings,
}

/// <summary>
/// A page of the six archetypes (Catalog browser, Game detail, Transfer queue, Wizard, Settings, status chrome).
/// They bind only to <c>Lapis.Launcher.Core</c>; the shell shows one rail for all of them.
/// </summary>
public abstract class FeaturePageViewModel : ViewModelBase
{
    public abstract string PageTitle { get; }

    public abstract FeatureNav Nav { get; }
}

/// <summary>
/// The one routing rule: every card, link, search result and tray item resolves through
/// <see cref="ICatalogService.ResolveAsync"/> to the single game page; Discover, Depot and peer pages are data for
/// it, never screens of their own.
/// </summary>
public interface IFeatureNavigator
{
    /// <summary>Opens the game page for <paramref name="key"/>: the record's page when there is one, else the catalog item's.</summary>
    Task OpenGameAsync(CatalogKey key, string? title = null, string? posterUrl = null);

    /// <summary>Opens the game page for a record (or a server game's id the record is bound to).</summary>
    Task OpenGameAsync(Guid id);

    void OpenLibrary();

    void OpenDiscover();

    void OpenDepot();

    void OpenPeers();

    void OpenDownloads();

    void OpenSettings(string? section = null);
}
