using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Lapis.Launcher.Views;

public partial class ServerSelectionView : UserControl
{
    public ServerSelectionView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        ViewBackground.Apply(BackgroundImage);

        ServerAddressTextBox.Focus();
    }
}
