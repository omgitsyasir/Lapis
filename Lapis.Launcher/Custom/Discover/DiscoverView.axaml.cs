using Avalonia;
using Avalonia.Controls;

namespace Lapis.Launcher.Custom.Discover;

public partial class DiscoverView : UserControl
{
    public DiscoverView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (DataContext is DiscoverViewModel model)
            _ = model.LoadAsync();
    }
}
