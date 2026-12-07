using System;
using Avalonia;
using Avalonia.Controls;
using LANCommander.Launcher.Custom.CloudSync;
using LANCommander.Launcher.ViewModels.Components;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Views;

public partial class CloudStatusView : UserControl
{
    private CloudStatusViewModel? _viewModel;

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
    }

    private void Release()
    {
        _viewModel?.Dispose();
        _viewModel = null;
        Root.DataContext = null;
    }
}
