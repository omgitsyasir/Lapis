using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>
/// Shown in the shell's rail column while a Discover page is the content (the shell's own rail is hidden then,
/// as it doesn't know these pages). Follows <c>ShellViewModel.ContentView</c>.
/// </summary>
public partial class DiscoverRail : UserControl
{
    public const string PageName = "Discover";

    private ShellViewModel? _shell;

    public DiscoverRail()
    {
        InitializeComponent();
        IsVisible = false;
    }

    /// <summary>Whether <paramref name="view"/> is one of Discover's pages.</summary>
    public static bool IsDiscoverPage(object? view) => view is DiscoverViewModel or DiscoverDetailViewModel;

    /// <summary>Opens Discover as a root page.</summary>
    public static void Open(IServiceProvider? services)
    {
        if (services?.GetService<DiscoverViewModel>() is { } discover && services.GetService<INavigationService>() is { } navigation)
            navigation.NavigateTo(discover, clearHistory: true, initializeAsync: () => discover.LoadAsync());
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shell != null)
            _shell.PropertyChanged -= OnShellChanged;

        _shell = DataContext as ShellViewModel;

        if (_shell != null)
            _shell.PropertyChanged += OnShellChanged;

        Refresh();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.ContentView))
            Refresh();
    }

    private void Refresh() => IsVisible = IsDiscoverPage(_shell?.ContentView);
}
