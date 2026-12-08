using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay.Input;

/// <summary>
/// Watches the keyboard and controllers globally while a game runs (<see cref="Start"/> / <see cref="Stop"/>),
/// about 60 times a second on its own thread. Raises <see cref="ToggleRequested"/> for the overlay shortcut,
/// the Guide button or the LB + RB + Back chord (as Settings → Overlay allows), and, while
/// <see cref="DrawerOpen"/>, <see cref="Navigate"/> for controller navigation. Events come on the poll thread.
/// </summary>
public sealed class OverlayInputService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(16);

    private readonly LapisOverlayOptions _options;
    private readonly ILogger<OverlayInputService> _logger;
    private readonly Func<IOverlayInputBackend> _backendFactory;
    private readonly Dictionary<int, ChordDetector> _chords = new();
    private readonly Dictionary<int, PadNavigator> _navigators = new();
    private readonly object _gate = new();
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private IReadOnlyList<PadState> _pads = Array.Empty<PadState>();
    private bool _hotkeyWasDown;
    private volatile bool _drawerOpen;
    private volatile bool _resetNavigation;

    public OverlayInputService(LapisOverlayOptions options, ILogger<OverlayInputService> logger)
        : this(options, logger, () => IOverlayInputBackend.Create(logger))
    {
    }

    internal OverlayInputService(LapisOverlayOptions options, ILogger<OverlayInputService> logger, Func<IOverlayInputBackend> backendFactory)
    {
        _options = options;
        _logger = logger;
        _backendFactory = backendFactory;
    }

    /// <summary>Open or close the overlay.</summary>
    public event Action? ToggleRequested;

    /// <summary>A controller moved around the open drawer.</summary>
    public event Action<OverlayNavCommand>? Navigate;

    public bool IsRunning => _thread != null;

    /// <summary>The drawer is showing: controllers navigate it. Setting it forgets buttons already held.</summary>
    public bool DrawerOpen
    {
        get => _drawerOpen;
        set
        {
            _drawerOpen = value;
            _resetNavigation = true;
        }
    }

    /// <summary>The controllers connected at the last poll.</summary>
    public IReadOnlyList<PadState> Controllers => _pads;

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null)
                return;

            _stop = new CancellationTokenSource();
            _thread = new Thread(() => Run(_stop.Token)) { IsBackground = true, Name = "LapisOverlayInput" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _stop?.Cancel();
            _stop = null;
            _thread = null;
        }
    }

    private void Run(CancellationToken token)
    {
        IOverlayInputBackend backend;

        try
        {
            backend = _backendFactory();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Overlay] Input couldn't start; the overlay can't be opened");
            return;
        }

        _logger.LogInformation("[Overlay] Watching for the overlay shortcut ({Hotkey}) and controllers via {Backend}", _options.ParsedHotkey, backend.Description);

        using (backend)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Tick(backend, DateTime.UtcNow);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[Overlay] Input poll failed");
                }

                token.WaitHandle.WaitOne(PollInterval);
            }
        }

        _pads = Array.Empty<PadState>();
    }

    /// <summary>One poll: reads everything and raises what it calls for.</summary>
    internal void Tick(IOverlayInputBackend backend, DateTime now)
    {
        var pads = backend.PollPads();
        _pads = pads;

        var toggle = false;

        if (_options.OverlayEnabled)
        {
            var hotkeyDown = backend.IsHotkeyDown(_options.ParsedHotkey);
            toggle = hotkeyDown && !_hotkeyWasDown;
            _hotkeyWasDown = hotkeyDown;
        }

        var reset = _resetNavigation;
        _resetNavigation = false;

        foreach (var pad in pads)
        {
            if (!_chords.TryGetValue(pad.Index, out var chord))
                _chords[pad.Index] = chord = new ChordDetector();

            if (!_navigators.TryGetValue(pad.Index, out var navigator))
                _navigators[pad.Index] = navigator = new PadNavigator();

            if (reset)
                navigator.Reset(pad.Buttons);

            if (chord.Update(pad.Buttons, _options.OverlayEnabled && _options.GuideButton, _options.OverlayEnabled && _options.ControllerChord))
            {
                toggle = true;
                navigator.Reset(pad.Buttons);
                continue;
            }

            if (!_drawerOpen)
                continue;

            foreach (var command in navigator.Update(pad.Buttons, pad.LeftX, pad.LeftY, now))
                Navigate?.Invoke(command);
        }

        // Forget controllers that went away, so one plugged back in starts clean
        foreach (var gone in _chords.Keys.Where(i => pads.All(p => p.Index != i)).ToList())
        {
            _chords.Remove(gone);
            _navigators.Remove(gone);
        }

        if (toggle)
            ToggleRequested?.Invoke();
    }

    public void Dispose() => Stop();
}
