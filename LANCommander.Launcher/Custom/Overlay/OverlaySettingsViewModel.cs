using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>A choice in a settings list: what's shown and the value behind it.</summary>
public sealed record OverlayChoice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

/// <summary>Settings → Overlay: toasts, the in-game drawer, and what every game runs with unless it says otherwise.</summary>
public sealed partial class OverlaySettingsViewModel : ObservableObject
{
    private readonly LapisRuntimeOverrides? _runtime;
    private bool _loading;

    [ObservableProperty]
    private string _hotkeyText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHotkeyError))]
    private string? _hotkeyError;

    [ObservableProperty]
    private OverlayChoice<ToastCorner> _selectedCorner;

    [ObservableProperty]
    private OverlayChoice<int> _selectedMilestoneStep;

    [ObservableProperty]
    private OverlayChoice<int> _defaultPrimaryController;

    [ObservableProperty]
    private bool _defaultIsolateController;

    [ObservableProperty]
    private bool _defaultUnlockAllDlc;

    public OverlaySettingsViewModel(LapisOverlayOptions options, LapisRuntimeOverrides? runtime)
    {
        Options = options;
        _runtime = runtime;
        _loading = true;

        _hotkeyText = options.ParsedHotkey.ToString();
        _selectedCorner = Corners.First(c => c.Value == options.ToastCorner);
        _selectedMilestoneStep = MilestoneSteps.FirstOrDefault(s => s.Value == options.MilestoneStepPercent) ?? MilestoneSteps[2];

        var defaults = runtime?.GetDefaults() ?? GameRuntimeSettings.Default;
        _defaultPrimaryController = ControllerSlots.FirstOrDefault(s => s.Value == defaults.PrimaryController) ?? ControllerSlots[0];
        _defaultIsolateController = defaults.IsolateController;
        _defaultUnlockAllDlc = defaults.UnlockAllDlc;

        _loading = false;
    }

    /// <summary>Bound directly for the toggles and the duration.</summary>
    public LapisOverlayOptions Options { get; }

    public bool HasRuntime => _runtime != null;

    public bool HasHotkeyError => !string.IsNullOrEmpty(HotkeyError);

    public IReadOnlyList<OverlayChoice<ToastCorner>> Corners { get; } =
    [
        new("Bottom right", ToastCorner.BottomRight),
        new("Top right", ToastCorner.TopRight),
        new("Bottom left", ToastCorner.BottomLeft),
    ];

    public IReadOnlyList<OverlayChoice<int>> MilestoneSteps { get; } =
        LapisOverlayOptions.MilestoneSteps.Select(s => new OverlayChoice<int>($"Every {s}%", s)).ToList();

    public static IReadOnlyList<OverlayChoice<int>> ControllerSlots { get; } =
        Enumerable.Range(0, 4).Select(i => new OverlayChoice<int>(i == 0 ? "Slot 0 (first controller)" : $"Slot {i}", i)).ToList();

    partial void OnHotkeyTextChanged(string value)
    {
        if (OverlayHotkey.TryParse(value, out var hotkey))
        {
            HotkeyError = null;
            Options.Hotkey = hotkey.ToString();
        }
        else
        {
            HotkeyError = "Use modifiers and one key, e.g. Shift+Tab, Ctrl+Alt+O or F10. A letter or digit needs a modifier.";
        }
    }

    [RelayCommand]
    private void ResetHotkey() => HotkeyText = LapisOverlayOptions.DefaultHotkey;

    partial void OnSelectedCornerChanged(OverlayChoice<ToastCorner> value) => Options.ToastCorner = value.Value;

    partial void OnSelectedMilestoneStepChanged(OverlayChoice<int> value) => Options.MilestoneStepPercent = value.Value;

    partial void OnDefaultPrimaryControllerChanged(OverlayChoice<int> value) => SaveDefaults();

    partial void OnDefaultIsolateControllerChanged(bool value) => SaveDefaults();

    partial void OnDefaultUnlockAllDlcChanged(bool value) => SaveDefaults();

    private void SaveDefaults()
    {
        if (_loading || _runtime == null)
            return;

        _runtime.SaveDefaults(new GameRuntimeSettings(DefaultPrimaryController.Value, DefaultIsolateController, DefaultUnlockAllDlc));
    }
}

/// <summary>A game's Manage → Lapis Runtime: its own controller and DLC choices, else the defaults.</summary>
public sealed partial class GameRuntimeOverridesViewModel : ObservableObject
{
    private readonly Guid _gameId;
    private readonly LapisRuntimeOverrides _runtime;
    private bool _loading;

    [ObservableProperty]
    private OverlayChoice<int?> _primaryController;

    [ObservableProperty]
    private OverlayChoice<bool?> _isolateController;

    [ObservableProperty]
    private OverlayChoice<bool?> _unlockAllDlc;

    [ObservableProperty]
    private string _effectiveText = "";

    public GameRuntimeOverridesViewModel(Guid gameId, LapisRuntimeOverrides runtime)
    {
        _gameId = gameId;
        _runtime = runtime;
        _loading = true;

        var defaults = runtime.GetDefaults();

        PrimaryChoices =
        [
            new($"Default (slot {defaults.PrimaryController})", null),
            .. OverlaySettingsViewModel.ControllerSlots.Select(s => new OverlayChoice<int?>(s.Label, s.Value)),
        ];
        IsolateChoices = Toggle(defaults.IsolateController);
        DlcChoices = Toggle(defaults.UnlockAllDlc);

        var saved = runtime.GetOverride(gameId);
        _primaryController = PrimaryChoices.FirstOrDefault(c => c.Value == saved.PrimaryController) ?? PrimaryChoices[0];
        _isolateController = IsolateChoices.First(c => c.Value == saved.IsolateController);
        _unlockAllDlc = DlcChoices.First(c => c.Value == saved.UnlockAllDlc);

        _loading = false;
        Describe();
    }

    public IReadOnlyList<OverlayChoice<int?>> PrimaryChoices { get; }

    public IReadOnlyList<OverlayChoice<bool?>> IsolateChoices { get; }

    public IReadOnlyList<OverlayChoice<bool?>> DlcChoices { get; }

    private static IReadOnlyList<OverlayChoice<bool?>> Toggle(bool fallback) =>
    [
        new($"Default ({(fallback ? "on" : "off")})", null),
        new("On", true),
        new("Off", false),
    ];

    partial void OnPrimaryControllerChanged(OverlayChoice<int?> value) => Save();

    partial void OnIsolateControllerChanged(OverlayChoice<bool?> value) => Save();

    partial void OnUnlockAllDlcChanged(OverlayChoice<bool?> value) => Save();

    private void Save()
    {
        if (_loading)
            return;

        _runtime.SaveOverride(_gameId, new GameRuntimeOverride(PrimaryController.Value, IsolateController.Value, UnlockAllDlc.Value));
        Describe();
    }

    private void Describe()
    {
        var env = _runtime.GetEnvironment(_gameId);
        EffectiveText = "At launch: " + string.Join("  ", env.Select(e => $"{e.Key}={e.Value}"));
    }
}
