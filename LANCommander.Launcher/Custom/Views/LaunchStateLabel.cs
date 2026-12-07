using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LANCommander.Launcher.Custom.CloudSync;
using LANCommander.Launcher.ViewModels.Components;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Views;

/// <summary>
/// The play button's label while a launch is under way: "Starting" through the pre-launch scripts and
/// save download, then "Running" as soon as the SDK starts the game's process. The action bar only
/// learns the game is running from its half-second poll, and not at all for a process that exits
/// before the poll sees it.
/// </summary>
public class LaunchStateLabel : TextBlock
{
    private CloudSyncTracker? _tracker;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public LaunchStateLabel()
    {
        Text = "Starting";
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _tracker = App.Services?.GetService<CloudSyncTracker>();

        if (_tracker != null)
            _tracker.StatusChanged += OnTrackerChanged;

        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_tracker != null)
            _tracker.StatusChanged -= OnTrackerChanged;

        _tracker = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Update();
    }

    private void OnTrackerChanged(Guid gameId) => Dispatcher.UIThread.Post(Update);

    private void Update()
    {
        var launched = _tracker != null
            && DataContext is GameActionBarViewModel actionBar
            && _tracker.IsLaunched(actionBar.GameId);

        Text = launched ? "Running" : "Starting";
    }
}
