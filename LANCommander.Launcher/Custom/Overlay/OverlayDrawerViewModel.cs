using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Identity;
using LANCommander.Launcher.Custom.Overlay.Input;
using LANCommander.Launcher.Services;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>A running game the overlay is for.</summary>
public sealed class OverlayGame(Guid gameId, string installDirectory, DateTime startedAt)
{
    public Guid GameId { get; } = gameId;

    public string InstallDirectory { get; } = installDirectory;

    public DateTime StartedAt { get; } = startedAt;

    public string Title { get; set; } = "Game";

    /// <summary>Windows: the game's window, the foreground one when the overlay last opened.</summary>
    public IntPtr Window { get; set; }
}

/// <summary>What the drawer asks of whoever shows it.</summary>
public interface IOverlayHost
{
    void CloseOverlay();

    /// <summary>Hides the drawer, asks the game for a screenshot, else takes one; says what happened.</summary>
    Task<string> TakeScreenshotAsync();
}

/// <summary>The in-game overlay drawer: four tabs, switched with LB / RB or clicked.</summary>
public sealed partial class OverlayDrawerViewModel : ObservableObject, IDisposable
{
    public static readonly string[] TabNames = ["Achievements", "Session", "Controllers", "Quick Actions"];

    private readonly IOverlayHost _host;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAchievementsTab), nameof(IsSessionTab), nameof(IsControllersTab), nameof(IsActionsTab))]
    private int _selectedTab;

    public OverlayDrawerViewModel(OverlayGame game, IServiceProvider services, IOverlayHost host)
    {
        _host = host;
        Game = game;
        Achievements = new OverlayAchievementsViewModel(game.GameId, services.GetService<AchievementService>());
        Session = new OverlaySessionViewModel(game, services);
        Controllers = new OverlayControllersViewModel(game.GameId, services);
        Actions = new OverlayActionsViewModel(game, services, host);
    }

    public OverlayGame Game { get; }

    public string Title => Game.Title;

    public OverlayAchievementsViewModel Achievements { get; }

    public OverlaySessionViewModel Session { get; }

    public OverlayControllersViewModel Controllers { get; }

    public OverlayActionsViewModel Actions { get; }

    public bool IsAchievementsTab => SelectedTab == 0;

    public bool IsSessionTab => SelectedTab == 1;

    public bool IsControllersTab => SelectedTab == 2;

    public bool IsActionsTab => SelectedTab == 3;

    [RelayCommand]
    private void SelectTab(string index) => SelectedTab = int.Parse(index, CultureInfo.InvariantCulture);

    [RelayCommand]
    public void NextTab() => SelectedTab = (SelectedTab + 1) % TabNames.Length;

    [RelayCommand]
    public void PreviousTab() => SelectedTab = (SelectedTab + TabNames.Length - 1) % TabNames.Length;

    [RelayCommand]
    private void Close() => _host.CloseOverlay();

    public Task LoadAsync() => Achievements.LoadAsync();

    public void Dispose()
    {
        Achievements.Dispose();
        Session.Dispose();
        Controllers.Dispose();
        Actions.Dispose();
    }
}

public enum OverlayAchievementFilter
{
    All,
    InProgress,
    Unlocked,
    Locked,
}

/// <summary>The Achievements tab: search, filter, progress bars, and the spoiler toggle (Y), kept live.</summary>
public sealed partial class OverlayAchievementsViewModel : ObservableObject, IDisposable
{
    private readonly Guid _gameId;
    private readonly AchievementService? _service;
    private readonly List<AchievementItemViewModel> _all = new();

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsInProgress), nameof(IsUnlocked), nameof(IsLocked))]
    private OverlayAchievementFilter _filter;

    [ObservableProperty]
    private bool _showSpoilers;

    [ObservableProperty]
    private string _summaryText = "";

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _emptyText = "Loading achievements...";

    public OverlayAchievementsViewModel(Guid gameId, AchievementService? service)
    {
        _gameId = gameId;
        _service = service;

        if (_service != null)
        {
            _service.Changed += OnChanged;
            _service.ProgressChanged += OnProgressChanged;
        }
    }

    public ObservableCollection<AchievementItemViewModel> Visible { get; } = new();

    public bool HasVisible => Visible.Count > 0;

    public bool IsAll => Filter == OverlayAchievementFilter.All;

    public bool IsInProgress => Filter == OverlayAchievementFilter.InProgress;

    public bool IsUnlocked => Filter == OverlayAchievementFilter.Unlocked;

    public bool IsLocked => Filter == OverlayAchievementFilter.Locked;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnFilterChanged(OverlayAchievementFilter value) => ApplyFilter();

    partial void OnShowSpoilersChanged(bool value)
    {
        foreach (var item in _all)
            item.SetRevealSecret(value);

        ApplyFilter();
    }

    [RelayCommand]
    private void SetFilter(string filter) => Filter = Enum.Parse<OverlayAchievementFilter>(filter);

    [RelayCommand]
    public void ToggleSpoilers() => ShowSpoilers = !ShowSpoilers;

    public async Task LoadAsync()
    {
        if (_service == null)
        {
            EmptyText = "Achievements aren't available.";
            return;
        }

        try
        {
            var list = await _service.GetAsync(_gameId, refresh: false);

            Dispatcher.UIThread.Post(() =>
            {
                foreach (var item in _all)
                    item.Dispose();

                _all.Clear();

                foreach (var info in list?.Achievements ?? [])
                {
                    var item = new AchievementItemViewModel(info, _service);
                    item.SetRevealSecret(ShowSpoilers);
                    _all.Add(item);
                }

                EmptyText = _all.Count == 0 ? "This game has no achievements on the server." : "Nothing matches.";
                ApplyFilter();
            });
        }
        catch (Exception)
        {
            EmptyText = "Achievements couldn't be loaded.";
        }
    }

    /// <summary>Whether a row shows under <paramref name="filter"/> and <paramref name="search"/> (name or description, ignoring case).</summary>
    public static bool Matches(AchievementItemViewModel item, OverlayAchievementFilter filter, string? search)
    {
        var include = filter switch
        {
            OverlayAchievementFilter.InProgress => !item.Unlocked && item.MaxProgress > 0 && item.CurrentProgress > 0,
            OverlayAchievementFilter.Unlocked => item.Unlocked,
            OverlayAchievementFilter.Locked => !item.Unlocked,
            _ => true,
        };

        if (!include || string.IsNullOrWhiteSpace(search))
            return include;

        var term = search.Trim();

        return item.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (item.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
            || item.ApiName.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter()
    {
        var shown = _all
            .Where(i => Matches(i, Filter, SearchText))
            .OrderBy(i => i.Unlocked)
            .ThenByDescending(i => i.HasProgress ? i.ProgressPercent : -1)
            .ThenBy(i => i.IsSecret)
            .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Visible.Clear();

        foreach (var item in shown)
            Visible.Add(item);

        var unlocked = _all.Count(i => i.Unlocked);
        SummaryText = _all.Count == 0 ? "" : $"{unlocked} / {_all.Count} unlocked";
        Percent = _all.Count == 0 ? 0 : 100.0 * unlocked / _all.Count;
        OnPropertyChanged(nameof(HasVisible));
    }

    private void OnChanged(Guid gameId)
    {
        if (gameId == _gameId)
            _ = LoadAsync();
    }

    private void OnProgressChanged(Guid gameId, IReadOnlyList<AchievementProgressChange> changes)
    {
        if (gameId != _gameId)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var change in changes)
                _all.FirstOrDefault(i => i.ApiName == change.ApiName)?.ApplyProgress(change.Current, change.Max);

            ApplyFilter();
        });
    }

    public void Dispose()
    {
        if (_service != null)
        {
            _service.Changed -= OnChanged;
            _service.ProgressChanged -= OnProgressChanged;
        }

        foreach (var item in _all)
            item.Dispose();
    }
}

/// <summary>A live stat row: its value now and how far it moved this session.</summary>
public sealed record OverlayStatRow(string Name, string Value, string Delta, bool HasDelta);

/// <summary>A Rich Presence key and its value.</summary>
public sealed record OverlayPresenceRow(string Key, string Value);

/// <summary>The Session & Rich Presence tab: timer, presence banner, live stats, identity, bridge pill.</summary>
public sealed partial class OverlaySessionViewModel : ObservableObject, IDisposable
{
    private readonly OverlayGame _game;
    private readonly LiveSessionStore? _live;
    private readonly BridgeRuntime? _runtime;
    private readonly DispatcherTimer _timer;

    [ObservableProperty]
    private string _elapsedText = "0:00";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    [ObservableProperty]
    private string _personaName = "";

    [ObservableProperty]
    private string _steamId = "";

    [ObservableProperty]
    private string _bridgeText = "No bridge";

    [ObservableProperty]
    private bool _bridgeConnected;

    [ObservableProperty]
    private string _saveActivityText = "No save writes yet this session.";

    public OverlaySessionViewModel(OverlayGame game, IServiceProvider services)
    {
        _game = game;
        _live = services.GetService<LiveSessionStore>();
        _runtime = services.GetService<BridgeRuntime>();

        if (_live != null)
            _live.Changed += OnLiveChanged;

        if (services.GetService<LapisPlayerIdentity>() is { } identity)
        {
            SteamId = identity.GetSteamId();
            _ = LoadPersonaAsync(identity);
        }

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
        Refresh();
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public ObservableCollection<OverlayStatRow> Stats { get; } = new();

    public ObservableCollection<OverlayPresenceRow> Presence { get; } = new();

    public bool HasStats => Stats.Count > 0;

    public bool HasPresence => Presence.Count > 0;

    private async Task LoadPersonaAsync(LapisPlayerIdentity identity)
    {
        try
        {
            var name = await identity.GetPersonaNameAsync();
            Dispatcher.UIThread.Post(() => PersonaName = name);
        }
        catch
        {
            // The badge shows the ID alone
        }
    }

    private void OnLiveChanged(Guid gameId)
    {
        if (gameId == _game.GameId)
            Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        var snapshot = _live?.Get(_game.GameId);
        var started = snapshot?.StartedAt ?? _game.StartedAt;
        var elapsed = DateTime.UtcNow - started;

        ElapsedText = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");
        StatusText = snapshot?.StatusText;
        SaveActivityText = OverlayActionsViewModel.DescribeSaveActivity(snapshot);

        Sync(Stats, snapshot?.Stats.Select(s => new OverlayStatRow(s.Name, FormatNumber(s.Current),
            s.Delta == 0 ? "" : (s.Delta > 0 ? "+" : "") + FormatNumber(s.Delta), s.Delta != 0)).ToList() ?? []);
        Sync(Presence, snapshot?.Presence.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => new OverlayPresenceRow(p.Key, p.Value)).ToList() ?? []);
        OnPropertyChanged(nameof(HasStats));
        OnPropertyChanged(nameof(HasPresence));

        if (_runtime?.GetRunState(_game.GameId) is { } run)
        {
            var clients = _runtime.GetConnectedClients(_game.GameId);
            BridgeConnected = clients > 0;
            BridgeText = clients > 0
                ? $"Bridge v{BridgeMessages.ProtocolVersion} · {run.Profile.Profile.Transport} · {clients} connected"
                : $"Bridge · {run.Profile.Profile.Transport} · waiting for the game";
        }
        else
        {
            BridgeConnected = false;
            BridgeText = "No bridge for this game";
        }
    }

    private static void Sync<T>(ObservableCollection<T> target, List<T> items)
    {
        if (target.SequenceEqual(items))
            return;

        target.Clear();

        foreach (var item in items)
            target.Add(item);
    }

    internal static string FormatNumber(double value)
        => Math.Abs(value % 1) < 1e-9 ? value.ToString("N0", CultureInfo.CurrentCulture) : value.ToString("N2", CultureInfo.CurrentCulture);

    public void Dispose()
    {
        _timer.Stop();

        if (_live != null)
            _live.Changed -= OnLiveChanged;
    }
}

/// <summary>A connected controller in the Controllers tab.</summary>
public sealed partial class OverlayControllerRow(int index, string name, Action<int> select) : ObservableObject
{
    public int Index { get; } = index;

    [RelayCommand]
    private void Select() => select(Index);

    public string Name { get; } = name;

    public string Slot => $"Slot {Index}";

    [ObservableProperty]
    private bool _isPrimary;
}

/// <summary>
/// The Controllers tab: the connected controllers, which is player one, and whether the others are hidden from
/// the game. Saved as the game's override and sent live (<c>controller.primary</c>).
/// </summary>
public sealed partial class OverlayControllersViewModel : ObservableObject, IDisposable
{
    private readonly Guid _gameId;
    private readonly LapisRuntimeOverrides? _overrides;
    private readonly BridgeRuntime? _runtime;
    private readonly OverlayInputService? _input;
    private readonly DispatcherTimer _timer;
    private bool _loading;

    [ObservableProperty]
    private int _primaryIndex;

    [ObservableProperty]
    private bool _isolate;

    [ObservableProperty]
    private string _statusMessage = "";

    public OverlayControllersViewModel(Guid gameId, IServiceProvider services)
    {
        _gameId = gameId;
        _overrides = services.GetService<LapisRuntimeOverrides>();
        _runtime = services.GetService<BridgeRuntime>();
        _input = services.GetService<OverlayInputService>();

        _loading = true;
        var settings = _overrides?.Resolve(gameId) ?? GameRuntimeSettings.Default;
        PrimaryIndex = settings.PrimaryController;
        Isolate = settings.IsolateController;
        _loading = false;

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshControllers());
        _timer.Start();
        RefreshControllers();
    }

    public ObservableCollection<OverlayControllerRow> Controllers { get; } = new();

    public bool HasControllers => Controllers.Count > 0;

    public void SetPrimary(int index) => PrimaryIndex = index;

    partial void OnPrimaryIndexChanged(int value)
    {
        foreach (var row in Controllers)
            row.IsPrimary = row.Index == value;

        if (!_loading)
            _ = ApplyAsync();
    }

    partial void OnIsolateChanged(bool value)
    {
        if (!_loading)
            _ = ApplyAsync();
    }

    private void RefreshControllers()
    {
        var pads = _input?.Controllers ?? Array.Empty<PadState>();

        if (Controllers.Select(c => (c.Index, c.Name)).SequenceEqual(pads.Select(p => (p.Index, p.Name))))
            return;

        Controllers.Clear();

        foreach (var pad in pads)
            Controllers.Add(new OverlayControllerRow(pad.Index, pad.Name, SetPrimary) { IsPrimary = pad.Index == PrimaryIndex });

        OnPropertyChanged(nameof(HasControllers));
    }

    private async Task ApplyAsync()
    {
        try
        {
            if (_overrides != null)
            {
                var current = _overrides.GetOverride(_gameId);
                _overrides.SaveOverride(_gameId, current with { PrimaryController = PrimaryIndex, IsolateController = Isolate });
            }

            var sent = _runtime != null ? await _runtime.SendPrimaryControllerAsync(_gameId, PrimaryIndex, Isolate) : 0;

            StatusMessage = sent > 0
                ? $"Slot {PrimaryIndex} is player one{(Isolate ? ", others hidden" : "")}: sent to the game."
                : $"Saved: slot {PrimaryIndex}{(Isolate ? ", others hidden" : "")} from the next launch (the game isn't listening now).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't apply: {ex.Message}";
        }
    }

    public void Dispose() => _timer.Stop();
}

/// <summary>The Quick Actions tab: sync saves now, screenshot, exit the game.</summary>
public sealed partial class OverlayActionsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan ExitConfirmWindow = TimeSpan.FromSeconds(4);

    private readonly OverlayGame _game;
    private readonly IServiceProvider _services;
    private readonly IOverlayHost _host;
    private readonly LiveSessionStore? _live;
    private DateTime _exitArmedAt = DateTime.MinValue;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncSavesCommand))]
    private bool _isSyncing;

    [ObservableProperty]
    private string _saveActivityText = "";

    [ObservableProperty]
    private string _syncStatus = "";

    [ObservableProperty]
    private string _screenshotStatus = "";

    [ObservableProperty]
    private string _exitLabel = "Exit Game";

    public OverlayActionsViewModel(OverlayGame game, IServiceProvider services, IOverlayHost host)
    {
        _game = game;
        _services = services;
        _host = host;
        _live = services.GetService<LiveSessionStore>();

        if (_live != null)
            _live.Changed += OnLiveChanged;

        SaveActivityText = DescribeSaveActivity(_live?.Get(game.GameId));
    }

    /// <summary>What the game wrote to its cloud saves this session, from <c>cloud.file</c> messages.</summary>
    public static string DescribeSaveActivity(LiveSessionSnapshot? snapshot)
    {
        if (snapshot?.LastCloudFile is not { } last)
            return "No save writes reported this session.";

        var ago = DateTime.UtcNow - last.At;
        var when = ago.TotalSeconds < 60 ? "just now" : ago.TotalMinutes < 60 ? $"{(int)ago.TotalMinutes} min ago" : last.At.ToLocalTime().ToString("HH:mm");
        var size = last.Bytes is { } b ? $" ({FormatBytes(b)})" : "";

        return $"{snapshot.CloudWrites} save write{(snapshot.CloudWrites == 1 ? "" : "s")} this session · last: {last.Op} {System.IO.Path.GetFileName(last.Path)}{size}, {when}";
    }

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    private void OnLiveChanged(Guid gameId)
    {
        if (gameId == _game.GameId)
            Dispatcher.UIThread.Post(() => SaveActivityText = DescribeSaveActivity(_live?.Get(gameId)));
    }

    private bool CanSync() => !IsSyncing;

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncSavesAsync()
    {
        IsSyncing = true;
        SyncStatus = "Uploading saves...";

        try
        {
            using var scope = _services.CreateScope();
            var saves = scope.ServiceProvider.GetRequiredService<SaveService>();

            await saves.UploadAsync(_game.InstallDirectory, _game.GameId);
            SyncStatus = $"Saves uploaded at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            _services.GetService<ILogger<OverlayActionsViewModel>>()?.LogWarning(ex, "[Overlay] Save upload for game {GameId} failed", _game.GameId);
            SyncStatus = $"Upload failed: {ex.Message}";
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [RelayCommand]
    private async Task TakeScreenshotAsync()
    {
        ScreenshotStatus = "Taking a screenshot...";
        ScreenshotStatus = await _host.TakeScreenshotAsync();
    }

    /// <summary>First press arms, a second within <see cref="ExitConfirmWindow"/> stops the game.</summary>
    [RelayCommand]
    private async Task ExitGameAsync()
    {
        if (DateTime.UtcNow - _exitArmedAt > ExitConfirmWindow)
        {
            _exitArmedAt = DateTime.UtcNow;
            ExitLabel = "Press again to exit";
            _ = DisarmLaterAsync();
            return;
        }

        _exitArmedAt = DateTime.MinValue;
        ExitLabel = "Exiting...";

        try
        {
            _host.CloseOverlay();
            await _services.GetRequiredService<GameClient>().Stop(_game.GameId);
        }
        catch (Exception ex)
        {
            ExitLabel = $"Couldn't exit: {ex.Message}";
        }
    }

    private async Task DisarmLaterAsync()
    {
        await Task.Delay(ExitConfirmWindow);

        if (DateTime.UtcNow - _exitArmedAt >= ExitConfirmWindow)
            ExitLabel = "Exit Game";
    }

    public void Dispose()
    {
        if (_live != null)
            _live.Changed -= OnLiveChanged;
    }
}
