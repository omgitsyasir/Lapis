using Avalonia;
using Avalonia.Controls;

namespace Lapis.Launcher.Features.Catalog;

public partial class CatalogView : UserControl
{
    public static readonly StyledProperty<double> TileWidthProperty = AvaloniaProperty.Register<CatalogView, double>(nameof(TileWidth), PosterGrid.MinWidth);

    public static readonly StyledProperty<double> TileHeightProperty = AvaloniaProperty.Register<CatalogView, double>(nameof(TileHeight), PosterGrid.MinWidth * PosterGrid.Ratio);

    public CatalogView()
    {
        InitializeComponent();
    }

    /// <summary>A poster card's width, from the page's width (<see cref="PosterGrid"/>).</summary>
    public double TileWidth
    {
        get => GetValue(TileWidthProperty);
        private set => SetValue(TileWidthProperty, value);
    }

    public double TileHeight
    {
        get => GetValue(TileHeightProperty);
        private set => SetValue(TileHeightProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (DataContext is CatalogViewModel model)
            _ = model.LoadAsync();
    }

    private void OnContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var (_, width, height) = PosterGrid.Measure(e.NewSize.Width);
        TileWidth = width;
        TileHeight = height;
    }
}
