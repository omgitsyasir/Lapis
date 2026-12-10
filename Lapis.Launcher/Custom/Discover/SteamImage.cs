using System;
using Avalonia;
using Avalonia.Controls;
using Lapis.Launcher.Controls;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>
/// An image streamed from Valve's CDN through <see cref="AsyncImage"/> (memory only, never on disk), switching to
/// <see cref="Fallback"/> when <see cref="Url"/> can't be loaded (not every game has library art).
/// </summary>
public sealed class SteamImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty = AvaloniaProperty.Register<SteamImage, string?>(nameof(Url));

    public static readonly StyledProperty<string?> FallbackProperty = AvaloniaProperty.Register<SteamImage, string?>(nameof(Fallback));

    public static readonly StyledProperty<int> DecodeWidthProperty = AvaloniaProperty.Register<SteamImage, int>(nameof(DecodeWidth));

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

    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (!Streams)
            return;

        if (change.Property == UrlProperty || change.Property == DecodeWidthProperty)
        {
            AsyncImage.SetDecodeWidth(this, DecodeWidth);
            AsyncImage.SetSource(this, Url);
        }
        else if (change.Property == AsyncImage.FailedProperty && change.GetNewValue<bool>()
                 && Fallback is { Length: > 0 } fallback && AsyncImage.GetSource(this) != fallback)
        {
            AsyncImage.SetSource(this, fallback);
        }
    }
}
