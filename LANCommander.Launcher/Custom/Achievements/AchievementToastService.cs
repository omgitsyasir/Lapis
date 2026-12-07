using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using LANCommander.Launcher.Custom.Views;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>An unlock to announce.</summary>
public sealed record AchievementToast(string Title, string? Description, string? IconPath);

/// <summary>
/// Shows achievement unlocks one after another as <see cref="AchievementToastWindow"/>s in the bottom-right
/// corner of the display the player is looking at. Safe to call from any thread.
/// </summary>
public sealed class AchievementToastService(ILogger<AchievementToastService> logger)
{
    /// <summary>How long each toast stays up, fades included.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    private readonly Queue<AchievementToast> _queue = new();
    private readonly object _gate = new();
    private bool _showing;

    public void Show(AchievementToast toast)
    {
        lock (_gate)
        {
            _queue.Enqueue(toast);

            if (_showing)
                return;

            _showing = true;
        }

        Dispatcher.UIThread.Post(() => _ = DrainAsync());
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            AchievementToast toast;

            lock (_gate)
            {
                if (_queue.Count == 0)
                {
                    _showing = false;
                    return;
                }

                toast = _queue.Dequeue();
            }

            try
            {
                var window = new AchievementToastWindow(toast);
                await window.PresentAsync(Duration);
            }
            catch (Exception ex)
            {
                // A toast is a nicety: the unlock is already queued for the server
                logger.LogWarning(ex, "Couldn't show the achievement toast for {Title}", toast.Title);
            }
        }
    }
}
