using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Launcher.Custom.Overlay;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>Settings → Compatibility: the default runner, prefix root and Proton switches, and the runners found.</summary>
public sealed partial class CompatibilitySettingsViewModel : ObservableObject
{
    private readonly LapisCompatibility _compatibility;
    private bool _loading;

    [ObservableProperty]
    private IReadOnlyList<OverlayChoice<string>> _runnerChoices = [];

    [ObservableProperty]
    private OverlayChoice<string>? _defaultRunner;

    [ObservableProperty]
    private string _prefixRoot = "";

    [ObservableProperty]
    private bool _dxvk;

    [ObservableProperty]
    private bool _esync;

    [ObservableProperty]
    private bool _fsync;

    [ObservableProperty]
    private string _runnersText = "";

    public CompatibilitySettingsViewModel(LapisCompatibility compatibility)
    {
        _compatibility = compatibility;
        _loading = true;

        var defaults = compatibility.Settings.GetDefaults();

        _prefixRoot = defaults.PrefixRoot;
        _dxvk = defaults.Dxvk;
        _esync = defaults.Esync;
        _fsync = defaults.Fsync;

        Load(compatibility.GetRunners(), defaults.DefaultRunner);

        _loading = false;
    }

    public string DefaultPrefixRoot => LapisCompatibilitySettings.DefaultPrefixRoot;

    [RelayCommand]
    private void Rescan()
    {
        _loading = true;
        Load(_compatibility.Rescan(), DefaultRunner?.Value ?? RunnerChoice.Auto);
        _loading = false;
    }

    private void Load(IReadOnlyList<CompatibilityRunner> runners, string selected)
    {
        var auto = CompatibilityRuntimeScanner.Auto(runners);

        RunnerChoices =
        [
            new($"Auto ({(auto != null ? auto.Label : "nothing found")})", RunnerChoice.Auto),
            .. runners.Select(r => new OverlayChoice<string>(r.Label, r.Id)),
            new("Native (never wrap)", RunnerChoice.Native),
        ];

        DefaultRunner = RunnerChoices.FirstOrDefault(c => string.Equals(c.Value, selected, StringComparison.OrdinalIgnoreCase))
            ?? RunnerChoices[0];

        RunnersText = runners.Count == 0
            ? "No runners found. Install umu-launcher, GE-Proton (into ~/.steam/root/compatibilitytools.d), Proton through Steam, or Wine."
            : string.Join("\n", runners.Select(r => $"{r.Label}  →  {r.ExecutablePath}"));
    }

    partial void OnDefaultRunnerChanged(OverlayChoice<string>? value) => Save();

    partial void OnPrefixRootChanged(string value) => Save();

    partial void OnDxvkChanged(bool value) => Save();

    partial void OnEsyncChanged(bool value) => Save();

    partial void OnFsyncChanged(bool value) => Save();

    private void Save()
    {
        if (_loading)
            return;

        _compatibility.Settings.SaveDefaults(new CompatibilityDefaults(DefaultRunner?.Value ?? RunnerChoice.Auto, PrefixRoot ?? "", Dxvk, Esync, Fsync));
    }
}

/// <summary>Manage → Lapis Runtime → Compatibility: the game's runner and its prefix's actions.</summary>
public sealed partial class GameCompatibilityViewModel : ObservableObject
{
    private readonly Guid _gameId;
    private readonly LapisCompatibility _compatibility;
    private readonly bool _loading;

    [ObservableProperty]
    private OverlayChoice<string?> _runner;

    [ObservableProperty]
    private string _prefixPath = "";

    [ObservableProperty]
    private string _effectiveText = "";

    [ObservableProperty]
    private string _statusMessage = "";

    /// <summary>Why some of the game's actions don't show here (marked for another platform); empty when none are hidden.</summary>
    [ObservableProperty]
    private string _hiddenActionsNotice = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResetLabel))]
    private bool _confirmingReset;

    public GameCompatibilityViewModel(Guid gameId, LapisCompatibility compatibility)
    {
        _gameId = gameId;
        _compatibility = compatibility;
        _loading = true;

        var runners = compatibility.GetRunners();
        var defaultChoice = compatibility.Settings.GetDefaults().DefaultRunner;
        var defaultLabel = RunnerChoice.IsAuto(defaultChoice) ? "Auto"
            : RunnerChoice.IsNative(defaultChoice) ? "Native"
            : runners.FirstOrDefault(r => r.Id == defaultChoice)?.Label ?? defaultChoice;

        Choices =
        [
            new($"Default ({defaultLabel})", null),
            new("Auto (Linux builds native, Windows through the best runner)", RunnerChoice.Auto),
            .. runners.Select(r => new OverlayChoice<string?>(r.Label, r.Id)),
            new("Native (never wrap)", RunnerChoice.Native),
        ];

        var saved = compatibility.Settings.GetGameRunner(gameId);
        _runner = Choices.FirstOrDefault(c => string.Equals(c.Value, saved, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];
        _prefixPath = CompatibilityLaunchPlanner.WinePrefixFor(compatibility.GetCompatDataPath(gameId));

        _loading = false;
        Describe();
        _ = LoadHiddenActionsNoticeAsync();
    }

    private async System.Threading.Tasks.Task LoadHiddenActionsNoticeAsync()
    {
        var notice = await _compatibility.GetHiddenActionsNoticeAsync(_gameId);

        if (!string.IsNullOrEmpty(notice))
            Avalonia.Threading.Dispatcher.UIThread.Post(() => HiddenActionsNotice = notice);
    }

    public IReadOnlyList<OverlayChoice<string?>> Choices { get; }

    public string ResetLabel => ConfirmingReset ? "Click again to delete the prefix" : "Reset Prefix";

    partial void OnRunnerChanged(OverlayChoice<string?> value)
    {
        if (_loading)
            return;

        _compatibility.Settings.SaveGameRunner(_gameId, value.Value);
        Describe();
    }

    private void Describe()
    {
        var choice = _compatibility.Settings.ResolveRunner(_gameId);

        if (RunnerChoice.IsNative(choice))
        {
            EffectiveText = "Runs as it is, never through Wine.";
            return;
        }

        var runner = _compatibility.GetGameRunner(_gameId, out var note);

        EffectiveText = runner == null
            ? "Windows programs can't run: no Proton, umu-run or Wine was found."
            : $"Linux builds run natively; Windows programs through {runner.Label}.{(note != null ? " " + note + "." : "")}";
    }

    [RelayCommand]
    private void OpenPrefix()
    {
        ConfirmingReset = false;

        try
        {
            StatusMessage = $"Opened {_compatibility.OpenPrefix(_gameId)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open the prefix: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RunWinecfg()
    {
        ConfirmingReset = false;

        try
        {
            StatusMessage = $"Started winecfg through {_compatibility.RunWinecfg(_gameId)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't start winecfg: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ResetPrefix()
    {
        if (!ConfirmingReset)
        {
            ConfirmingReset = true;
            StatusMessage = "Resetting deletes the prefix, with any saves, settings and installed runtimes inside it. Saves not in the cloud are lost.";
            return;
        }

        ConfirmingReset = false;

        try
        {
            _compatibility.ResetPrefix(_gameId);
            StatusMessage = "Prefix deleted. The next launch creates a fresh one.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't reset the prefix: {ex.Message}";
        }
    }
}
