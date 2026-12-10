using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Lapis.Launcher.Services;
using Lapis.Launcher.Views.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>
/// Discover in the nav rail: opens <see cref="DiscoverViewModel"/> as a root page (history cleared, like Library
/// and Depot), lit when its rail says <c>ActivePage="Discover"</c>.
/// </summary>
public partial class DiscoverNav : UserControl
{
    public DiscoverNav()
    {
        InitializeComponent();
        IsVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        IsVisible = App.Services?.GetService<DiscoverViewModel>() != null;
        Entry.Classes.Set("active", this.FindAncestorOfType<NavRail>()?.ActivePage == DiscoverRail.PageName);
    }

    private void OnClick(object? sender, RoutedEventArgs e) => DiscoverRail.Open(App.Services);
}
