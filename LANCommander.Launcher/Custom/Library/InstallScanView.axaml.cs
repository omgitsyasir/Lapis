using Avalonia.Controls;
using Avalonia.Interactivity;
using LANCommander.Launcher.Custom;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Library;

public partial class InstallScanView : UserControl
{
    private readonly InstallScanViewModel? _viewModel;

    public InstallScanView()
    {
        InitializeComponent();

        // Settings binds this view's DataContext to its own view model; the scan keeps its own on Root
        if (App.Services?.GetService<InstallScanService>() is { } scanner)
        {
            var api = App.Services.GetService<LapisApiClient>();
            _viewModel = new InstallScanViewModel(scanner, () => api?.IsOnline == true);
            Root.DataContext = _viewModel;
            IsVisible = true;
        }
    }

    private void OnRowToggled(object? sender, RoutedEventArgs e) => _viewModel?.SelectionChanged();
}
