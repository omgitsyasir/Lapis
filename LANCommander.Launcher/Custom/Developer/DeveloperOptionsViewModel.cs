using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.SDK;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>Settings → Developer Options: the toggles, the toast test and the live dev log.</summary>
public sealed partial class DeveloperOptionsViewModel : ObservableObject, IDisposable
{
    private readonly LapisDevLog? _log;
    private readonly AchievementToastService? _toasts;
    private readonly ConcurrentQueueBuffer _incoming = new();
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(250) };

    [ObservableProperty]
    private bool _showBridge = true;

    [ObservableProperty]
    private bool _showLaunch = true;

    [ObservableProperty]
    private bool _showSync = true;

    /// <summary>Keep the newest line in view as lines arrive.</summary>
    [ObservableProperty]
    private bool _follow = true;

    [ObservableProperty]
    private string _statusMessage = "";

    public DeveloperOptionsViewModel(IServiceProvider services)
    {
        Options = services.GetService<LapisDeveloperOptions>();
        _log = services.GetService<LapisDevLog>();
        _toasts = services.GetService<AchievementToastService>();

        if (Options != null)
            Options.PropertyChanged += OnOptionsChanged;

        if (_log != null)
        {
            _log.EntryAdded += _incoming.Add;
            _log.Cleared += OnCleared;
        }

        _flush.Tick += (_, _) => Flush();
        _flush.Start();

        Rebuild();
    }

    /// <summary>Null in fixtures, which don't register Lapis services.</summary>
    public LapisDeveloperOptions? Options { get; }

    public bool IsAvailable => Options != null;

    public bool IsEnabled => Options?.Enabled == true;

    /// <summary>The lines the filters let through, oldest first.</summary>
    public ObservableCollection<DevLogEntry> Lines { get; } = new();

    /// <summary>Raised after lines are added, so the view can scroll to the newest when <see cref="Follow"/>.</summary>
    public event Action? LinesAdded;

    public static string LogDirectory => AppPaths.GetConfigPath("Logs");

    partial void OnShowBridgeChanged(bool value) => Rebuild();

    partial void OnShowLaunchChanged(bool value) => Rebuild();

    partial void OnShowSyncChanged(bool value) => Rebuild();

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LapisDeveloperOptions.Enabled))
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsEnabled)));
    }

    private bool Passes(DevLogEntry entry) => entry.Category switch
    {
        DevLogCategory.Bridge => ShowBridge,
        DevLogCategory.Launch => ShowLaunch,
        DevLogCategory.Sync => ShowSync,
        _ => true,
    };

    private void Rebuild()
    {
        _incoming.Drain();
        Lines.Clear();

        foreach (var entry in _log?.Snapshot() ?? [])
        {
            if (Passes(entry))
                Lines.Add(entry);
        }

        LinesAdded?.Invoke();
    }

    private void Flush()
    {
        var batch = _incoming.Drain();

        if (batch.Count == 0)
            return;

        foreach (var entry in batch.Where(Passes))
            Lines.Add(entry);

        while (Lines.Count > LapisDevLog.Capacity)
            Lines.RemoveAt(0);

        LinesAdded?.Invoke();
    }

    private void OnCleared() => Dispatcher.UIThread.Post(() =>
    {
        _incoming.Drain();
        Lines.Clear();
    });

    /// <summary>The visible lines as text, for Copy Logs.</summary>
    public string GetText() => string.Join(Environment.NewLine, Lines.Select(l => l.ToString()));

    [RelayCommand]
    private void Clear()
    {
        _log?.Clear();
        Lines.Clear();
        StatusMessage = "";
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);

            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo { FileName = LogDirectory, UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", $"\"{LogDirectory}\"") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open {LogDirectory}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void TestToast()
    {
        if (_toasts == null)
        {
            StatusMessage = "Toasts aren't available here.";
            return;
        }

        _toasts.Show(new AchievementToast("Test Achievement", $"Toasts work. Shown {DateTime.Now:HH:mm:ss}.", SampleIconPath()) { Force = true });
        StatusMessage = "Test toast sent: it shows in the corner Settings → Overlay picks, on the display you're looking at.";
    }

    /// <summary>The Lapis gem as a file, which is what toasts take for an icon.</summary>
    private static string? SampleIconPath()
    {
        try
        {
            var path = AppPaths.GetConfigPath("Cache", "Lapis", "test-toast.png");

            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                using var asset = AssetLoader.Open(new Uri("avares://LANCommander.Launcher/Custom/Assets/lapis.png"));
                using var file = File.Create(path);
                asset.CopyTo(file);
            }

            return path;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _flush.Stop();

        if (Options != null)
            Options.PropertyChanged -= OnOptionsChanged;

        if (_log != null)
        {
            _log.EntryAdded -= _incoming.Add;
            _log.Cleared -= OnCleared;
        }
    }

    /// <summary>Lines from any thread, handed to the UI a batch at a time.</summary>
    private sealed class ConcurrentQueueBuffer
    {
        private readonly object _gate = new();
        private List<DevLogEntry> _items = new();

        public void Add(DevLogEntry entry)
        {
            lock (_gate)
                _items.Add(entry);
        }

        public List<DevLogEntry> Drain()
        {
            lock (_gate)
            {
                var items = _items;
                _items = new List<DevLogEntry>();
                return items;
            }
        }
    }
}
