using System;
using Avalonia;
using Avalonia.Controls;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.CloudSync;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.Launcher.ViewModels.Components;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Views;

public partial class CloudStatusView : UserControl
{
    private CloudStatusViewModel? _viewModel;
    private BridgeStatusPillViewModel? _bridgePill;

    public CloudStatusView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Rebuild();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Release();
    }

    private void Rebuild()
    {
        Release();

        if (DataContext is not GameActionBarViewModel actionBar || VisualRoot == null)
            return;

        // Absent in fixtures, which mirror the launcher's registrations by hand: the block then shows "Up to date"
        var tracker = App.Services?.GetService<CloudSyncTracker>();

        _viewModel = new CloudStatusViewModel(actionBar, tracker);
        Root.DataContext = _viewModel;

        var profiles = App.Services?.GetService<BridgeProfileStore>();

        // Developer Options' bridge pill; absent (hidden) in fixtures. It also fetches the game's profile
        // when the page opens, so the cache follows the server even with the pill hidden.
        if (App.Services?.GetService<BridgeScanner>() is { } scanner && App.Services.GetService<LapisDeveloperOptions>() is { } options)
        {
            _bridgePill = new BridgeStatusPillViewModel(actionBar, scanner, App.Services.GetService<BridgeRuntime>(), options, profiles);
            BridgePill.DataContext = _bridgePill;
        }
    }

    private void Release()
    {
        _viewModel?.Dispose();
        _viewModel = null;
        Root.DataContext = null;

        _bridgePill?.Dispose();
        _bridgePill = null;
        BridgePill.DataContext = null;
    }
}
