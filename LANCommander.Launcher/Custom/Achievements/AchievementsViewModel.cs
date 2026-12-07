using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LANCommander.Custom.Contracts.Achievements;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// One game's achievements for the game page: the progress card in the details rail and the Achievements
/// tab share it. Follows <see cref="AchievementService.Changed"/>, so an unlock during play shows at once.
/// </summary>
public sealed partial class AchievementsViewModel : ObservableObject, IDisposable
{
    private const int RecentCount = 4;
    private const int NextCount = 3;

    private readonly AchievementService? _service;
    private readonly CancellationTokenSource _cancellation = new();
    private int _loadVersion;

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

    public AchievementsViewModel(AchievementService? service)
    {
        _service = service;

        if (_service != null)
            _service.Changed += OnServiceChanged;
    }

    /// <summary>Shows <paramref name="gameId"/>'s achievements: the cache at once, then the server's.</summary>
    public async Task LoadAsync(Guid gameId)
    {
        var version = Interlocked.Increment(ref _loadVersion);

        GameId = gameId;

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
                item = new AchievementItemViewModel(info, _service);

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
            _service.Changed -= OnServiceChanged;

        foreach (var item in Items)
            item.Dispose();

        _cancellation.Dispose();
    }
}

/// <summary>One achievement row or icon.</summary>
public sealed partial class AchievementItemViewModel : ObservableObject, IDisposable
{
    private readonly AchievementService? _service;
    private AchievementInfo _info;
    private string? _loadedIconKey;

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

    public AchievementItemViewModel(AchievementInfo info, AchievementService? service)
    {
        _info = info;
        _service = service;
        Update(info);
    }

    public Guid Id => _info.Id;

    public void Update(AchievementInfo info)
    {
        _info = info;
        Unlocked = info.Unlocked;
        IsSecret = info.Hidden && !info.Unlocked;
        DisplayName = IsSecret ? "Hidden achievement" : info.DisplayName;
        Description = IsSecret ? "Keep playing to find out." : info.Description;
        UnlockedText = info.Unlocked && info.UnlockedAt is { } at
            ? "Unlocked " + at.ToLocalTime().ToString("d MMM yyyy, HH:mm")
            : info.Unlocked ? "Unlocked" : "";

        _ = LoadIconAsync();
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
