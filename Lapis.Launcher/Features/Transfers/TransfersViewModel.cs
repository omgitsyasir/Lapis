using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.P2P;

namespace Lapis.Launcher.Features.Transfers;

/// <summary>Transfers that don't go through the transfer manager (the server's own install queue), as cards.</summary>
public interface IExternalTransferFeed
{
    IReadOnlyList<TransferCardViewModel> Snapshot();

    event EventHandler? Changed;
}

/// <summary>
/// The Transfer queue archetype: <see cref="TransferManager"/> jobs (depot tools, peer swarms) and the server's
/// install queue as one list of <see cref="TransferCardViewModel"/>s, with <b>Incoming P2P Offers</b> above them.
/// Binds only to Core (the manager and <see cref="IP2PService"/>).
/// </summary>
public sealed partial class TransfersViewModel : FeaturePageViewModel, IDisposable
{
    private readonly TransferManager? _manager;
    private readonly IP2PService? _p2p;
    private readonly IReadOnlyList<IExternalTransferFeed> _feeds;
    private readonly Func<string> _defaultFolder;
    private readonly Func<string, Task>? _openFolder;
    private readonly Dictionary<Guid, TransferCardViewModel> _managed = [];

    public TransfersViewModel(TransferManager? manager, IP2PService? p2p, IEnumerable<IExternalTransferFeed> feeds, Func<string> defaultFolder, Func<string, Task>? openFolder = null)
    {
        _manager = manager;
        _p2p = p2p;
        _feeds = feeds.ToList();
        _defaultFolder = defaultFolder;
        _openFolder = openFolder;

        if (_manager != null)
            _manager.JobChanged += OnJobChanged;

        if (_p2p != null)
            _p2p.OffersChanged += OnOffersChanged;

        foreach (var feed in _feeds)
            feed.Changed += OnFeedChanged;
    }

    public override string PageTitle => "Downloads";

    public override FeatureNav Nav => FeatureNav.Downloads;

    public ObservableCollection<TransferCardViewModel> Cards { get; } = [];

    public ObservableCollection<OfferCardViewModel> Offers { get; } = [];

    /// <summary>Set by the view: the OS folder picker the offer cards use.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    [ObservableProperty]
    private bool _isLoading;

    public bool HasOffers => Offers.Count > 0;

    public bool IsEmpty => Cards.Count == 0 && Offers.Count == 0 && !IsLoading;

    public bool HasFinished => Cards.Any(c => !c.IsActive);

    public int ActiveCount => Cards.Count(c => c.IsActive);

    public async Task LoadAsync()
    {
        IsLoading = true;

        try
        {
            await ReloadJobsAsync();
            await ReloadOffersAsync();
        }
        finally
        {
            IsLoading = false;
            Raise();
        }
    }

    [RelayCommand]
    private async Task ClearFinished()
    {
        if (_manager != null)
            foreach (var card in Cards.Where(c => !c.IsActive && _managed.ContainsKey(c.Id)).ToList())
                await _manager.DiscardAsync(card.Id, deleteFiles: false);

        await ReloadJobsAsync();
        Raise();
    }

    // ----- Manager jobs -----

    private void OnJobChanged(object? sender, TransferChangedEventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            Apply(e.Job);
            Raise();
        });

    private async Task ReloadJobsAsync()
    {
        var jobs = _manager == null ? [] : await _manager.ListAsync(100);
        _managed.Clear();
        Cards.Clear();

        foreach (var job in jobs.OrderByDescending(j => j.IsActive).ThenByDescending(j => j.UpdatedOn))
            Cards.Add(CardFor(job));

        foreach (var feed in _feeds)
            foreach (var card in feed.Snapshot())
                Cards.Add(card);
    }

    private void Apply(TransferJob job)
    {
        if (_managed.TryGetValue(job.Id, out var card))
        {
            card.Update(job);
            return;
        }

        Cards.Insert(0, CardFor(job));
    }

    private TransferCardViewModel CardFor(TransferJob job)
    {
        var card = new TransferCardViewModel(job.Id, job.Title)
        {
            StopAction = () => _manager!.CancelAsync(job.Id),
            ResumeAction = () => _manager!.ResumeAsync(job.Id),
            DiscardAction = async () =>
            {
                await _manager!.DiscardAsync(job.Id, deleteFiles: false);
                await Dispatcher.UIThread.InvokeAsync(async () => await ReloadAfterDiscardAsync(job.Id));
            },
            OpenAction = () => job.Destination is { Length: > 0 } folder && _openFolder != null ? _openFolder(folder) : Task.CompletedTask,
        };
        card.Update(job);
        _managed[job.Id] = card;
        return card;
    }

    private Task ReloadAfterDiscardAsync(Guid id)
    {
        if (_managed.Remove(id, out var card))
            Cards.Remove(card);

        Raise();
        return Task.CompletedTask;
    }

    private void OnFeedChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = LoadAsync());

    // ----- Offers -----

    private void OnOffersChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = ReloadOffersAsync());

    private async Task ReloadOffersAsync()
    {
        Offers.Clear();

        if (_p2p is not { Status: P2PStatus.Running })
        {
            Raise();
            return;
        }

        var peers = (await _p2p.ListPeersAsync()).ToDictionary(p => p.PeerId, p => p.Name);

        foreach (var offer in await _p2p.ListOffersAsync())
        {
            var card = new OfferCardViewModel(offer, peers.GetValueOrDefault(offer.FromPeerId, offer.FromPeerId), _p2p,
                () => OfferCardViewModel.FolderFor(_defaultFolder(), offer.Title), () => PickFolder?.Invoke() ?? Task.FromResult<string?>(null));
            card.Answered += (_, _) =>
            {
                Offers.Remove(card);
                Raise();
            };
            Offers.Add(card);
        }

        Raise();
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(HasOffers));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasFinished));
        OnPropertyChanged(nameof(ActiveCount));
    }

    public void Dispose()
    {
        if (_manager != null)
            _manager.JobChanged -= OnJobChanged;

        if (_p2p != null)
            _p2p.OffersChanged -= OnOffersChanged;

        foreach (var feed in _feeds)
            feed.Changed -= OnFeedChanged;
    }
}
