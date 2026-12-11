using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Lapis.Launcher.Features.Catalog;

/// <summary>A shelf row: the arrows page through it by most of a screenful and grey out at the ends.</summary>
public partial class CatalogShelfRow : UserControl
{
    public CatalogShelfRow()
    {
        InitializeComponent();
        Row.ScrollChanged += (_, _) => UpdateArrows();
        Row.SizeChanged += (_, _) => UpdateArrows();
    }

    /// <summary>A page: the visible width less one card, so the card at the edge stays in view.</summary>
    internal double Step
    {
        get
        {
            var card = (this.FindAncestorOfType<CatalogView>()?.TileWidth ?? PosterGrid.MinWidth) + PosterGrid.Spacing;
            return Math.Max(card, Row.Viewport.Width - card);
        }
    }

    private void OnPrevious(object? sender, RoutedEventArgs e) => ScrollBy(-Step);

    private void OnNext(object? sender, RoutedEventArgs e) => ScrollBy(Step);

    internal void ScrollBy(double delta)
    {
        var max = Math.Max(0, Row.Extent.Width - Row.Viewport.Width);
        Row.Offset = new Vector(Math.Clamp(Row.Offset.X + delta, 0, max), 0);
    }

    private void UpdateArrows()
    {
        var max = Row.Extent.Width - Row.Viewport.Width;
        Previous.IsEnabled = Row.Offset.X > 0.5;
        Next.IsEnabled = Row.Offset.X < max - 0.5;
    }
}
