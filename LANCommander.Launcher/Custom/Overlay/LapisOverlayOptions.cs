using System;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>Where toasts appear on the display the player is looking at.</summary>
public enum ToastCorner
{
    BottomRight,
    TopRight,
    BottomLeft,
}

/// <summary>
/// Settings → Overlay: achievement and milestone toasts, and the in-game drawer with its shortcut and
/// controller triggers. Kept in <see cref="LapisStore"/> (<c>lapis.db</c>), the same for every server.
/// </summary>
public sealed partial class LapisOverlayOptions : ObservableObject
{
    public const string DefaultHotkey = "Shift+Tab";
    public const int MinDurationSeconds = 2;
    public const int MaxDurationSeconds = 15;

    /// <summary>The milestone steps offered: a toast each time progress crosses a multiple of this percentage.</summary>
    public static readonly int[] MilestoneSteps = [10, 20, 25, 50];

    private const string StoreKey = "overlay-options";

    private readonly LapisStore? _store;
    private readonly ILogger<LapisOverlayOptions>? _logger;
    private bool _loading;

    /// <summary>Unlocks and milestones pop up over games.</summary>
    [ObservableProperty]
    private bool _toastsEnabled = true;

    [ObservableProperty]
    private ToastCorner _toastCorner = ToastCorner.BottomRight;

    /// <summary>How long each toast stays up, in seconds.</summary>
    [ObservableProperty]
    private int _toastDurationSeconds = 5;

    /// <summary>Progress toward an achievement toasts at each <see cref="MilestoneStepPercent"/>.</summary>
    [ObservableProperty]
    private bool _milestoneToasts = true;

    [ObservableProperty]
    private int _milestoneStepPercent = 25;

    /// <summary>A soft chime plays with each unlock toast.</summary>
    [ObservableProperty]
    private bool _toastSound = true;

    /// <summary>The in-game drawer opens on the shortcut or the controller triggers below.</summary>
    [ObservableProperty]
    private bool _overlayEnabled = true;

    /// <summary>The keyboard shortcut, as <see cref="OverlayHotkey.TryParse"/> reads it.</summary>
    [ObservableProperty]
    private string _hotkey = DefaultHotkey;

    /// <summary>The controller's Guide (Xbox) button opens the drawer.</summary>
    [ObservableProperty]
    private bool _guideButton = true;

    /// <summary>LB + RB + Back together open the drawer (for controllers and streams without a Guide button).</summary>
    [ObservableProperty]
    private bool _controllerChord = true;

    /// <summary>Unsaved options with their defaults, for tests and fixtures.</summary>
    public LapisOverlayOptions()
    {
    }

    public LapisOverlayOptions(LapisStore store, ILogger<LapisOverlayOptions>? logger = null)
    {
        _store = store;
        _logger = logger;
        Load();
    }

    /// <summary>How long each toast stays up, clamped to what the setting allows.</summary>
    public TimeSpan ToastDuration => TimeSpan.FromSeconds(Math.Clamp(ToastDurationSeconds, MinDurationSeconds, MaxDurationSeconds));

    /// <summary>The parsed shortcut, else <see cref="DefaultHotkey"/>'s.</summary>
    public OverlayHotkey ParsedHotkey => OverlayHotkey.TryParse(Hotkey, out var hotkey) ? hotkey : OverlayHotkey.Default;

    /// <summary>Raised after any option changes and is saved.</summary>
    public event Action? Saved;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (!_loading)
            Save();
    }

    private void Load()
    {
        _loading = true;

        try
        {
            if (_store?.Get(StoreKey) is { } json && JsonSerializer.Deserialize<Stored>(json) is { } s)
            {
                ToastsEnabled = s.ToastsEnabled;
                ToastCorner = Enum.IsDefined(s.ToastCorner) ? s.ToastCorner : ToastCorner.BottomRight;
                ToastDurationSeconds = Math.Clamp(s.ToastDurationSeconds, MinDurationSeconds, MaxDurationSeconds);
                MilestoneToasts = s.MilestoneToasts;
                MilestoneStepPercent = Array.IndexOf(MilestoneSteps, s.MilestoneStepPercent) >= 0 ? s.MilestoneStepPercent : 25;
                ToastSound = s.ToastSound;
                OverlayEnabled = s.OverlayEnabled;
                Hotkey = string.IsNullOrWhiteSpace(s.Hotkey) ? DefaultHotkey : s.Hotkey;
                GuideButton = s.GuideButton;
                ControllerChord = s.ControllerChord;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Ignoring unreadable overlay options");
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save()
    {
        if (_store == null)
            return;

        try
        {
            _store.Set(StoreKey, JsonSerializer.Serialize(new Stored(ToastsEnabled, ToastCorner, ToastDurationSeconds, MilestoneToasts, MilestoneStepPercent,
                ToastSound, OverlayEnabled, Hotkey, GuideButton, ControllerChord)));
            Saved?.Invoke();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Overlay options couldn't be saved");
        }
    }

    private sealed record Stored(
        bool ToastsEnabled,
        ToastCorner ToastCorner,
        int ToastDurationSeconds,
        bool MilestoneToasts,
        int MilestoneStepPercent,
        bool ToastSound,
        bool OverlayEnabled,
        string? Hotkey,
        bool GuideButton,
        bool ControllerChord);
}
