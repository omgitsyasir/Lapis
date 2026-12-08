using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Overlay.Input;
using LANCommander.Launcher.Services;
using LANCommander.SDK.Plugins;
using LANCommander.SDK.Plugins.Events;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>
/// The in-game overlay's lifecycle. Follows launches and exits through the plugin events (and a watchdog for
/// launches that never report their exit), runs <see cref="OverlayInputService"/> only while a game does, and
/// opens or closes <see cref="OverlayDrawerWindow"/> for the most recently launched running game when the input
/// asks. Opening and closing tell the game through <c>overlay.state</c> (so the emulator raises
/// <c>GameOverlayActivated_t</c> and single-player games pause); closing hands focus back to the game's window.
/// </summary>
public sealed class OverlayCoordinator : IOverlayHost, IDisposable
{
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HideBeforeCapture = TimeSpan.FromMilliseconds(400);

    private readonly IServiceProvider _services;
    private readonly LapisOverlayOptions _options;
    private readonly OverlayInputService _input;
    private readonly ILogger<OverlayCoordinator> _logger;
    private readonly List<OverlayGame> _games = new();
    private readonly List<IDisposable> _subscriptions = new();
    private readonly object _gate = new();
    private OverlayDrawerWindow? _window;
    private OverlayGame? _openFor;
    private Timer? _watchdog;
    private int _started;

    public OverlayCoordinator(IServiceProvider services, LapisOverlayOptions options, OverlayInputService input, ILogger<OverlayCoordinator> logger)
    {
        _services = services;
        _options = options;
        _input = input;
        _logger = logger;
    }

    /// <summary>The drawer is showing.</summary>
    public bool IsOpen => _window != null;

    /// <summary>The game the overlay opens for: the most recently launched one still running.</summary>
    public OverlayGame? ActiveGame
    {
        get
        {
            lock (_gate)
                return _games.LastOrDefault();
        }
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        if (_services.GetService<IPluginEventBus>() is not { } bus)
        {
            _logger.LogWarning("[Overlay] No plugin event bus; the in-game overlay won't run");
            return;
        }

        _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>((e, _) => OnLaunch(e)));
        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, _) =>
        {
            OnExit(e.GameId);
            return Task.CompletedTask;
        }));

        _input.ToggleRequested += () => Dispatcher.UIThread.Post(() => Toggle(viaInput: true));
        _input.Navigate += command => Dispatcher.UIThread.Post(() => _window?.Navigate(command));
    }

    private Task OnLaunch(GameBeforeLaunchEvent e)
    {
        var game = new OverlayGame(e.GameId, e.InstallDirectory, DateTime.UtcNow);

        lock (_gate)
        {
            _games.RemoveAll(g => g.GameId == e.GameId);
            _games.Add(game);
        }

        _input.Start();
        EnsureWatchdog();
        _ = LoadTitleAsync(game);

        return Task.CompletedTask;
    }

    private void OnExit(Guid gameId)
    {
        bool none;

        lock (_gate)
        {
            _games.RemoveAll(g => g.GameId == gameId);
            none = _games.Count == 0;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_openFor?.GameId == gameId)
                CloseOverlay();
        });

        if (none)
            _input.Stop();
    }

    private void EnsureWatchdog()
    {
        if (Volatile.Read(ref _watchdog) != null)
            return;

        var timer = new Timer(_ => CheckRunning(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // Two launches at once: one timer wins, the other is thrown away
        if (Interlocked.CompareExchange(ref _watchdog, timer, null) != null)
        {
            timer.Dispose();
            return;
        }

        timer.Change(WatchdogInterval, WatchdogInterval);
    }

    /// <summary>
    /// A launch that throws never raises its exit event: drop games no longer running. Never throws, as it runs on
    /// a thread-pool timer, where an exception ends the process.
    /// </summary>
    private void CheckRunning()
    {
        try
        {
            if (_services.GetService<GameClient>() is not { } client)
                return;

            List<OverlayGame> games;

            lock (_gate)
                games = _games.ToList();

            foreach (var game in games.Where(g => DateTime.UtcNow - g.StartedAt > StartGrace && !BridgeRuntime.GameRunning(client, g.GameId)))
                OnExit(game.GameId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Overlay] Watchdog check failed; trying again at the next tick");
        }
    }

    private async Task LoadTitleAsync(OverlayGame game)
    {
        try
        {
            using var scope = _services.CreateScope();
            var local = await scope.ServiceProvider.GetRequiredService<GameService>().GetAsync(game.GameId);

            if (!string.IsNullOrWhiteSpace(local?.Title))
                game.Title = local.Title;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Overlay] Couldn't read game {GameId}'s title", game.GameId);
        }
    }

    /// <summary>Opens the drawer, or closes it. UI thread.</summary>
    public void Toggle(bool viaInput = false)
    {
        if (_window != null)
        {
            CloseOverlay();
            return;
        }

        if (!_options.OverlayEnabled || ActiveGame is not { } game)
            return;

        try
        {
            Open(game, viaInput);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Overlay] The overlay couldn't open");
            _window = null;
            _openFor = null;
            _input.DrawerOpen = false;
        }
    }

    private void Open(OverlayGame game, bool viaInput)
    {
        // The game's window is the foreground one right now; it gets focus back on close
        if (OperatingSystem.IsWindows() && GetForegroundWindow() is var foreground && foreground != IntPtr.Zero)
            game.Window = foreground;

        var viewModel = new OverlayDrawerViewModel(game, _services, this);
        var window = new OverlayDrawerWindow(viewModel, ScreenOf(game.Window), _options.ParsedHotkey.ToString());

        window.Closed += (_, _) =>
        {
            viewModel.Dispose();

            if (_window == window)
            {
                _window = null;
                _openFor = null;
                _input.DrawerOpen = false;
                _ = SendOverlayStateAsync(game.GameId, false);
                RestoreFocus(game);
            }
        };

        _window = window;
        _openFor = game;
        _input.DrawerOpen = true;

        window.Show();
        _ = viewModel.LoadAsync();
        _ = SendOverlayStateAsync(game.GameId, true);

        if (viaInput)
            window.FocusForController();

        _logger.LogInformation("[Overlay] Opened for game {GameId}", game.GameId);
    }

    public void CloseOverlay()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(CloseOverlay);
            return;
        }

        _window?.Close();
    }

    public async Task<string> TakeScreenshotAsync()
    {
        if (_openFor is not { } game)
            return "No game is running.";

        // Out of the way first: both the game's screenshot and ours should show the game, not the overlay
        CloseOverlay();
        await Task.Delay(HideBeforeCapture);

        string message, title;
        string? detail = null;
        var sent = await (_services.GetService<BridgeRuntime>()?.SendTriggerScreenshotAsync(game.GameId) ?? Task.FromResult(0));

        if (sent > 0)
        {
            title = "Screenshot taken";
            message = "The game took a screenshot (saved where its emulator keeps them).";
        }
        else if (await ScreenshotCapture.CaptureAsync(game.GameId, game.Window) is { } path)
        {
            title = "Screenshot saved";
            detail = System.IO.Path.GetFileName(path);
            message = $"Screenshot saved to {path}";
        }
        else
        {
            title = "Screenshot failed";
            message = detail = "Couldn't take a screenshot on this system.";
        }

        _logger.LogInformation("[Overlay] {Message}", message);
        _services.GetService<AchievementToastService>()?.Show(new AchievementToast(title, detail, null)
        {
            Kind = AchievementToastKind.Notice,
            Kicker = "SCREENSHOT",
            GameId = game.GameId,
        });

        return message;
    }

    private async Task SendOverlayStateAsync(Guid gameId, bool active)
    {
        try
        {
            if (_services.GetService<BridgeRuntime>() is { } runtime)
                await runtime.SendOverlayStateAsync(gameId, active);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Overlay] Couldn't send overlay.state to game {GameId}", gameId);
        }
    }

    /// <summary>The display the game's window is on, else the primary; null when no window can say (the drawer then picks).</summary>
    private static Avalonia.Platform.Screen? ScreenOf(IntPtr gameWindow)
    {
        if ((Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not { } window)
            return null;

        if (OperatingSystem.IsWindows() && gameWindow != IntPtr.Zero && GetWindowRect(gameWindow, out var rect))
        {
            var center = new PixelPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);

            if (window.Screens.ScreenFromPoint(center) is { } screen)
                return screen;
        }

        return window.Screens.Primary ?? window.Screens.All.FirstOrDefault();
    }

    private static void RestoreFocus(OverlayGame game)
    {
        if (OperatingSystem.IsWindows() && game.Window != IntPtr.Zero)
            SetForegroundWindow(game.Window);
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _watchdog?.Dispose();
        _input.Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
