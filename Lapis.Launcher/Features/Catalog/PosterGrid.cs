using System;

namespace Lapis.Launcher.Features.Catalog;

/// <summary>
/// Poster card sizes for a width, like the library's grid (<c>GamesGridView</c>: 2:3 covers, 12 px apart, filling
/// the row): as many columns of at least <see cref="MinWidth"/> as fit, between <see cref="MinColumns"/> and
/// <see cref="MaxColumns"/>, so a wide window gets bigger cards rather than more of them.
/// </summary>
public static class PosterGrid
{
    public const double MinWidth = 160;
    public const double Spacing = 12;
    public const double Ratio = 1.5;
    public const int MinColumns = 4;
    public const int MaxColumns = 7;

    /// <summary>The page's side margins and the scroll bar's room.</summary>
    public const double Padding = 64;

    public static (int Columns, double Width, double Height) Measure(double availableWidth)
    {
        var usable = Math.Max(availableWidth - Padding, MinColumns * (MinWidth + Spacing));
        var columns = (int)Math.Clamp(Math.Floor((usable + Spacing) / (MinWidth + Spacing)), MinColumns, MaxColumns);
        var width = Math.Floor((usable - Spacing * (columns - 1)) / columns) - 1; // a pixel spare, so the last card isn't wrapped by rounding
        return (columns, width, Math.Floor(width * Ratio));
    }
}
