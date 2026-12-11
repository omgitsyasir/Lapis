using System;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Lapis.Launcher.ViewModels.Components;

namespace Lapis.Launcher.Custom.CloudSync;

/// <summary>
/// The CLOUD STATUS block beside PLAY TIME and LAST PLAYED. Follows the game page's action bar for which
/// game it is, whether it's installed and when Play is pressed, and the <see cref="CloudSyncTracker"/>
/// for the rest.
/// </summary>
public sealed partial class CloudStatusViewModel : ObservableObject, IDisposable
{
    private readonly GameActionBarViewModel _actionBar;
    private readonly CloudSyncTracker? _tracker;

    // A window that times out raises nothing, so look again now and then while it says Syncing
    private readonly DispatcherTimer _syncingRefresh = new() { Interval = TimeSpan.FromSeconds(5) };

    [ObservableProperty]
    private CloudSyncStatus _status = CloudSyncStatus.UpToDate;

    [ObservableProperty]
    private bool _isVisible;

    public CloudStatusViewModel(GameActionBarViewModel actionBar, CloudSyncTracker? tracker)
    {
        _actionBar = actionBar;
        _tracker = tracker;

        _actionBar.PropertyChanged += OnActionBarChanged;
        _syncingRefresh.Tick += (_, _) => Refresh();

        if (_tracker != null)
        {
            _tracker.EnsureStarted();
            _tracker.StatusChanged += OnTrackerChanged;
        }

        Refresh();
    }

    private void OnActionBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GameActionBarViewModel.IsStarting):
                if (_actionBar.IsStarting)
                    _tracker?.BeginLaunch(_actionBar.GameId);
                else
                    _tracker?.EndLaunchAttempt(_actionBar.GameId);
                break;

            case nameof(GameActionBarViewModel.GameId):
            case nameof(GameActionBarViewModel.IsInstalled):
            case nameof(GameActionBarViewModel.IsOfflineMode):
            case nameof(GameActionBarViewModel.IsRunning):
            case nameof(GameActionBarViewModel.ShowsServerCloudStatus):
                Refresh();
                break;
        }
    }

    private void OnTrackerChanged(Guid gameId)
    {
        if (gameId != Guid.Empty && gameId != _actionBar.GameId)
            return;

        Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        // A game no server holds has no server cloud status (its save backups have their own page)
        IsVisible = _actionBar.IsInstalled && _actionBar.ShowsServerCloudStatus;

        if (_actionBar.IsOfflineMode)
            Status = CloudSyncStatus.Offline;
        else if (_tracker == null || _actionBar.GameId == Guid.Empty)
            Status = CloudSyncStatus.UpToDate;
        else
            Status = _tracker.GetStatus(_actionBar.GameId);

        _syncingRefresh.IsEnabled = Status == CloudSyncStatus.Syncing;
    }

    public void Dispose()
    {
        _actionBar.PropertyChanged -= OnActionBarChanged;
        _syncingRefresh.Stop();

        if (_tracker != null)
            _tracker.StatusChanged -= OnTrackerChanged;
    }
}
