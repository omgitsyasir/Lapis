using System;
using System.Threading;
using System.Threading.Tasks;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// Runs an action once per window however often it's triggered: the first <see cref="Trigger"/> starts
/// the window, later ones within it ride along, and the action runs when it ends. A trigger while the
/// action runs starts the next window, so nothing reported during a send waits for an unrelated event.
/// Unlike a trailing debounce, a steady stream of triggers can't hold the action off forever.
/// </summary>
public sealed class CoalescingTrigger : IDisposable
{
    private readonly TimeSpan _window;
    private readonly Func<Task> _action;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private bool _scheduled;
    private bool _disposed;

    public CoalescingTrigger(TimeSpan window, Func<Task> action)
    {
        _window = window;
        _action = action;
        _timer = new Timer(_ => _ = FireAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>A window is open: the action will run when it ends.</summary>
    public bool IsScheduled
    {
        get
        {
            lock (_gate)
                return _scheduled;
        }
    }

    public void Trigger()
    {
        lock (_gate)
        {
            if (_scheduled || _disposed)
                return;

            _scheduled = true;
            _timer.Change(_window, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task FireAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _scheduled = false;
        }

        try
        {
            await _action();
        }
        catch
        {
            // The action logs its own failures; what it didn't send stays queued for the next window
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _scheduled = false;
        }

        _timer.Dispose();
    }
}
