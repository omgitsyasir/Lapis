using Avalonia.Controls;
using Avalonia.Interactivity;
using Lapis.Launcher.ViewModels;
using Lapis.Launcher.Settings.Enums;

namespace Lapis.Launcher.Views;

public partial class GamesListView : UserControl
{
    public GamesListView()
    {
        InitializeComponent();
    }

    private void GridViewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GamesCollectionViewModel vm)
            vm.SelectedViewType = GameViewType.Grid;
    }

    private void ListViewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GamesCollectionViewModel vm)
            vm.SelectedViewType = GameViewType.List;
    }

    private void HorizontalViewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GamesCollectionViewModel vm)
            vm.SelectedViewType = GameViewType.Horizontal;
    }
}
