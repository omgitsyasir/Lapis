using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Developer;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// One game's achievements for the game page: the progress card in the details rail and the Achievements
/// tab share it. Follows <see cref="AchievementService.Changed"/>, so an unlock during play shows at once,
/// and <see cref="AchievementService.ProgressChanged"/>, which moves progress bars without reloading the list.
/// </summary>
public sealed partial class AchievementsViewModel : ObservableObject, IDisposable
{
    private const int RecentCount = 4;
    private const int NextCount = 3;

    private readonly AchievementService? _service;
    private readonly BridgeScanner? _scanner;
    private readonly LapisDeveloperOptions? _developer;
    private readonly CancellationTokenSource _cancellation = new();
    private int _loadVersion;

    /// <summary>Refresh is scanning files or talking to the server.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isRefreshing;

    /// <summary>What the last Refresh found; empty before one.</summary>
    [ObservableProperty]
    private string _refreshStatus = "";

    /// <summary>Developer Options are on: rows get Test Unlock.</summary>
    [ObservableProperty]
    private bool _showDeveloperTools;

    [ObservableProperty]
    private Guid _gameId;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>The game has achievements to show.</summary>
    [ObservableProperty]
    private bool _hasAchievements;

    [ObservableProperty]
    private int _unlockedCount;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _progressText = "";

    /// <summary>Why there's nothing to show, for the tab; empty when there is.</summary>
    [ObservableProperty]
    private string _emptyText = "";

    public ObservableCollection<AchievementItemViewModel> Items { get; } = new();

    public ObservableCollection<AchievementItemViewModel> Recent { get; } = new();

    public ObservableCollection<AchievementItemViewModel> Next { get; } = new();

    [ObservableProperty]
    private bool _hasRecent;

    [ObservableProperty]
    private bool _hasNext;

    private readonly BridgeRuntime? _runtime;

    public AchievementsViewModel(AchievementService? service, BridgeScanner? scanner = null, LapisDeveloperOptions? developer = null, BridgeRuntime? runtime = null)
    {
        _runtime = runtime;
        _service = service;
        _scanner = scanner;
        _developer = developer;

        if (_service != null)
        {
            _service.Changed += OnServiceChanged;
            _service.ProgressChanged += OnProgressChanged;
        }

        if (_developer != null)
        {
            _developer.PropertyChanged += OnDeveloperChanged;
            ShowDeveloperTools = _developer.Enabled;
        }
    }

    private void OnDeveloperChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LapisDeveloperOptions.Enabled))
            Dispatcher.UIThread.Post(() => ShowDeveloperTools = _developer?.Enabled == true);
    }

    partial void OnShowDeveloperToolsChanged(bool value)
    {
        foreach (var item in Items)
            item.ShowDeveloperTools = value;
    }

    private bool CanRefresh() => !IsRefreshing && _service != null && GameId != Guid.Empty;

    /// <summary>
    /// Backfills from the game's watched files (a one-shot scan of the profile's FileWatch endpoint), sends
    /// what's queued, and reloads the list from the server.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => ResyncAsync(force: false);

    /// <summary>Refresh, but forgetting the cached list and sending every earned unlock again, even ones the launcher already has.</summary>
    public Task ForceFullResyncAsync() => ResyncAsync(force: true);

    private async Task ResyncAsync(bool force)
    {
        if (_service == null || GameId == Guid.Empty)
            return;

        var gameId = GameId;

        IsRefreshing = true;
        RefreshStatus = force ? "Resyncing..." : "Refreshing...";

        try
        {
            BridgeScanResult? scan = null;
            GameAchievementsResponse? list;

            if (_scanner != null)
            {
                (scan, list) = await _scanner.ResyncAsync(gameId, force, _cancellation.Token);
            }
            else
            {
                if (force)
                    await _service.ForgetCacheAsync(gameId);

                list = await _service.SyncAndReloadAsync(gameId, _cancellation.Token);
            }

            if (gameId == GameId)
                Apply(list, _loadVersion);

            var server = !_service.IsAvailable ? " The server doesn't track achievements." : list == null ? " Couldn't reach the server." : "";

            RefreshStatus = (scan is { HasProfile: true, FileWatches: > 0 } ? scan.Summary : "Reloaded from the server.") + server;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            RefreshStatus = "Refresh failed: " + ex.Message;
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Developer Options: unlocks one achievement for real, end to end (queue, toast, server).</summary>
    internal async Task TestUnlockAsync(AchievementItemViewModel item)
    {
        if (_service == null || GameId == Guid.Empty)
            return;

        await _service.ReportUnlocksAsync(GameId, [new BridgeAchievementUnlock(item.ApiName, DateTime.UtcNow)], announce: true);

        // A running game connected over a pipe or socket hears about it too
        if (_runtime != null)
            await _runtime.NotifyAchievementUnlockAsync(GameId, item.ApiName);

        await _service.SyncAndReloadAsync(GameId, _cancellation.Token);
    }

    /// <summary>Shows <paramref name="gameId"/>'s achievements: the cache at once, then the server's.</summary>
    public async Task LoadAsync(Guid gameId)
    {
        var version = Interlocked.Increment(ref _loadVersion);

        if (gameId != GameId)
            RefreshStatus = "";

        GameId = gameId;
        RefreshCommand.NotifyCanExecuteChanged();

        if (_service == null || gameId == Guid.Empty)
        {
            Apply(null, version);
            EmptyText = "Achievements aren't available here.";
            return;
        }

        IsLoading = true;

        try
        {
            Apply(await _service.GetAsync(gameId, refresh: false, _cancellation.Token), version);

            if (_service.IsAvailable)
                Apply(await _service.GetAsync(gameId, refresh: true, _cancellation.Token), version);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
    }

    private void OnServiceChanged(Guid gameId)
    {
        if (gameId != GameId || _service == null)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            var version = _loadVersion;

            try
            {
                Apply(await _service.GetAsync(gameId, refresh: false, _cancellation.Token), version);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void OnProgressChanged(Guid gameId, IReadOnlyList<AchievementProgressChange> changes)
    {
        if (gameId != GameId)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (gameId != GameId)
                return;

            var items = Items.GroupBy(i => i.ApiName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (var change in changes)
            {
                if (items.TryGetValue(change.ApiName, out var item))
                    item.ApplyProgress(change.Current, change.Max);
            }
        });
    }

    private void Apply(GameAchievementsResponse? list, int version)
    {
        if (version != _loadVersion)
            return;

        // Unlocked first, newest first, the way the player reads progress; then the rest in schema order
        var ordered = (list?.Achievements ?? [])
            .OrderByDescending(a => a.Unlocked)
            .ThenByDescending(a => a.Unlocked ? a.UnlockedAt ?? DateTime.MinValue : DateTime.MinValue)
            .ThenBy(a => a.SortOrder)
            .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var existing = Items.ToDictionary(i => i.Id);

        Items.Clear();

        foreach (var info in ordered)
        {
            if (existing.TryGetValue(info.Id, out var item))
                item.Update(info);
            else
                item = new AchievementItemViewModel(info, _service, TestUnlockAsync) { ShowDeveloperTools = ShowDeveloperTools };

            Items.Add(item);
        }

        foreach (var removed in existing.Values.Except(Items))
            removed.Dispose();

        Replace(Recent, Items.Where(i => i.Unlocked).Take(RecentCount));
        Replace(Next, Items.Where(i => !i.Unlocked && !i.IsSecret).Take(NextCount));

        TotalCount = Items.Count;
        UnlockedCount = Items.Count(i => i.Unlocked);
        Percent = TotalCount == 0 ? 0 : 100.0 * UnlockedCount / TotalCount;
        ProgressText = $"{UnlockedCount} of {TotalCount} ({Math.Floor(Percent):0}%)";
        HasAchievements = TotalCount > 0;
        HasRecent = Recent.Count > 0;
        HasNext = Next.Count > 0;

        EmptyText = HasAchievements
            ? ""
            : _service?.IsAvailable == false
                ? "This server doesn't track achievements."
                : "This game has no achievements.";
    }

    private static void Replace(ObservableCollection<AchievementItemViewModel> target, IEnumerable<AchievementItemViewModel> items)
    {
        target.Clear();

        foreach (var item in items)
            target.Add(item);
    }

    public void Dispose()
    {
        _cancellation.Cancel();

        if (_service != null)
        {
            _service.Changed -= OnServiceChanged;
            _service.ProgressChanged -= OnProgressChanged;
        }

        if (_developer != null)
            _developer.PropertyChanged -= OnDeveloperChanged;

        foreach (var item in Items)
            item.Dispose();

        _cancellation.Dispose();
    }
}

/// <summary>One achievement row or icon.</summary>
public sealed partial class AchievementItemViewModel : ObservableObject, IDisposable
{
    private readonly AchievementService? _service;
    private readonly Func<AchievementItemViewModel, Task>? _testUnlock;
    private AchievementInfo _info;
    private string? _loadedIconKey;
    private bool _revealSecret;

    [ObservableProperty]
    private Bitmap? _icon;

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private bool _unlocked;

    /// <summary>Hidden and not yet unlocked: name and description stay secret.</summary>
    [ObservableProperty]
    private bool _isSecret;

    [ObservableProperty]
    private string _unlockedText = "";

    /// <summary>A locked, non-secret achievement that counts up: the row shows a progress bar.</summary>
    [ObservableProperty]
    private bool _hasProgress;

    [ObservableProperty]
    private int _currentProgress;

    [ObservableProperty]
    private int _maxProgress;

    /// <summary>0 to 100, for the bar.</summary>
    [ObservableProperty]
    private double _progressPercent;

    /// <summary><c>18 / 25</c></summary>
    [ObservableProperty]
    private string _progressLabel = "";

    /// <summary>Developer Options are on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTestUnlock))]
    private bool _showDeveloperTools;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestUnlockCommand))]
    private bool _isTestUnlocking;

    public AchievementItemViewModel(AchievementInfo info, AchievementService? service, Func<AchievementItemViewModel, Task>? testUnlock = null)
    {
        _info = info;
        _service = service;
        _testUnlock = testUnlock;
        Update(info);
    }

    public Guid Id => _info.Id;

    public string ApiName => _info.ApiName;

    /// <summary>A hidden achievement, locked or not (the overlay's spoiler toggle shows these).</summary>
    public bool IsHidden => _info.Hidden;

    /// <summary>The name, real even for a hidden achievement, for searching with spoilers shown.</summary>
    public string RealName => _info.DisplayName;

    /// <summary>Shows a locked hidden achievement's name and description (the overlay's spoiler toggle).</summary>
    public void SetRevealSecret(bool reveal)
    {
        if (_revealSecret == reveal)
            return;

        _revealSecret = reveal;
        Update(_info);
    }

    /// <summary>Developer Options' Test Unlock, on locked rows.</summary>
    public bool ShowTestUnlock => ShowDeveloperTools && !Unlocked && _testUnlock != null;

    partial void OnUnlockedChanged(bool value) => OnPropertyChanged(nameof(ShowTestUnlock));

    private bool CanTestUnlock() => !IsTestUnlocking;

    [RelayCommand(CanExecute = nameof(CanTestUnlock))]
    private async Task TestUnlockAsync()
    {
        if (_testUnlock == null)
            return;

        IsTestUnlocking = true;

        try
        {
            await _testUnlock(this);
        }
        finally
        {
            IsTestUnlocking = false;
        }
    }

    public void Update(AchievementInfo info)
    {
        _info = info;
        Unlocked = info.Unlocked;
        IsSecret = info.Hidden && !info.Unlocked && !_revealSecret;
        DisplayName = IsSecret ? "Hidden achievement" : info.DisplayName;
        Description = IsSecret ? "Keep playing to find out." : info.Description;
        UnlockedText = info.Unlocked && info.UnlockedAt is { } at
            ? "Unlocked " + at.ToLocalTime().ToString("d MMM yyyy, HH:mm")
            : info.Unlocked ? "Unlocked" : "";
        SetProgress(info.CurrentProgress, info.MaxProgress);

        _ = LoadIconAsync();
    }

    /// <summary>A running game reported progress; never moves the bar back.</summary>
    public void ApplyProgress(int current, int max)
    {
        _info.MaxProgress = LANCommander.Custom.Contracts.Achievements.AchievementProgressMath.MergeMax(_info.MaxProgress, 0, max);
        _info.CurrentProgress = LANCommander.Custom.Contracts.Achievements.AchievementProgressMath.MergeCurrent(_info.CurrentProgress, current, _info.MaxProgress);
        SetProgress(_info.CurrentProgress, _info.MaxProgress);
    }

    private void SetProgress(int current, int max)
    {
        CurrentProgress = current;
        MaxProgress = max;
        // Unlocked rows say so instead; a secret's progress would give it away
        HasProgress = !Unlocked && !IsSecret && max > 0;
        ProgressPercent = max > 0 ? Math.Clamp(100.0 * current / max, 0, 100) : 0;
        ProgressLabel = max > 0 ? $"{current:N0} / {max:N0}" : "";
    }

    private async Task LoadIconAsync()
    {
        if (_service == null)
            return;

        var gray = !_info.Unlocked;
        var key = $"{_info.Id}:{gray}";

        if (key == _loadedIconKey)
            return;

        _loadedIconKey = key;

        try
        {
            var path = await _service.GetIconPathAsync(_info, gray);

            if (path == null || key != _loadedIconKey)
                return;

            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return new Bitmap(stream);
            });

            Dispatcher.UIThread.Post(() =>
            {
                if (key != _loadedIconKey)
                {
                    bitmap.Dispose();
                    return;
                }

                var previous = Icon;
                Icon = bitmap;
                previous?.Dispose();
            });
        }
        catch (Exception)
        {
            // No icon; the view shows a placeholder
        }
    }

    public void Dispose()
    {
        _loadedIconKey = null;
        Icon?.Dispose();
        Icon = null;
    }
}
