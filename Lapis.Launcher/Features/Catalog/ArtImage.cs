using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Lapis.Launcher.Controls;

namespace Lapis.Launcher.Features.Catalog;

/// <summary>
/// An image shown from a local file or streamed over HTTP through <see cref="AsyncImage"/> (memory only, never on disk), switching to
/// <see cref="Fallback"/> when <see cref="Url"/> can't be loaded (not every game has library art), drawn with
/// <see cref="FallbackStretch"/> so a landscape header isn't cropped into a portrait frame. <see cref="UsingFallback"/>
/// says when it has, so a card can add the title.
/// </summary>
public sealed class ArtImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty = AvaloniaProperty.Register<ArtImage, string?>(nameof(Url));

    public static readonly StyledProperty<string?> FallbackProperty = AvaloniaProperty.Register<ArtImage, string?>(nameof(Fallback));

    public static readonly StyledProperty<Stretch> FallbackStretchProperty = AvaloniaProperty.Register<ArtImage, Stretch>(nameof(FallbackStretch), Stretch.Uniform);

    public static readonly StyledProperty<int> DecodeWidthProperty = AvaloniaProperty.Register<ArtImage, int>(nameof(DecodeWidth));

    public static readonly DirectProperty<ArtImage, bool> UsingFallbackProperty =
        AvaloniaProperty.RegisterDirect<ArtImage, bool>(nameof(UsingFallback), i => i.UsingFallback);

    private bool _usingFallback;
    private Stretch? _stretch;

    /// <summary>Off in view tests, so they never reach the CDN.</summary>
    internal static bool Streams { get; set; } = true;

    protected override Type StyleKeyOverride => typeof(Image);

    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    public string? Fallback
    {
        get => GetValue(FallbackProperty);
        set => SetValue(FallbackProperty, value);
    }

    public Stretch FallbackStretch
    {
        get => GetValue(FallbackStretchProperty);
        set => SetValue(FallbackStretchProperty, value);
    }

    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    public bool UsingFallback
    {
        get => _usingFallback;
        private set => SetAndRaise(UsingFallbackProperty, ref _usingFallback, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == UrlProperty || change.Property == DecodeWidthProperty)
        {
            if (_stretch is { } stretch)
                Stretch = stretch;

            _stretch = null;
            UsingFallback = false;

            if (!Streams)
                return;

            AsyncImage.SetDecodeWidth(this, DecodeWidth);
            AsyncImage.SetSource(this, Url);
        }
        else if (change.Property == AsyncImage.FailedProperty && change.GetNewValue<bool>() && !UsingFallback && Fallback is { Length: > 0 } fallback && Streams)
        {
            _stretch = Stretch;
            Stretch = FallbackStretch;
            UsingFallback = true;
            AsyncImage.SetSource(this, fallback);
        }
    }
}
