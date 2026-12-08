using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using LANCommander.Launcher.Custom.Overlay;
using LANCommander.Launcher.Custom.Views;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// Shows achievement unlocks and progress milestones one after another as <see cref="AchievementToastWindow"/>s
/// in the corner of the display the player is looking at that Settings → Overlay picks, for as long as it says,
/// with the unlock chime when it's on. Queued through <see cref="ToastQueue"/>. Safe to call from any thread.
/// </summary>
public sealed class AchievementToastService(ILogger<AchievementToastService> logger, LapisOverlayOptions? options = null)
{
    /// <summary>How long each toast stays up when no options are registered, fades included.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    private readonly ToastQueue _queue = new();
    private readonly object _gate = new();
    private bool _showing;

    /// <summary>Raised (any thread) for every toast accepted, shown or not; the overlay drawer lists them.</summary>
    public event Action<AchievementToast>? Announced;

    public void Show(AchievementToast toast)
    {
        Announced?.Invoke(toast);

        if (!toast.Force && options != null)
        {
            if (!options.ToastsEnabled)
                return;

            if (toast.Kind == AchievementToastKind.Milestone && !options.MilestoneToasts)
                return;
        }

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
                if (!_queue.TryDequeue(out toast))
                {
                    _showing = false;
                    return;
                }
            }

            try
            {
                if (toast.Kind == AchievementToastKind.Unlock && (options?.ToastSound ?? false))
                    ToastChime.Play();

                var window = new AchievementToastWindow(toast);
                await window.PresentAsync(options?.ToastDuration ?? Duration, options?.ToastCorner ?? ToastCorner.BottomRight);
            }
            catch (Exception ex)
            {
                // A toast is a nicety: the unlock is already queued for the server
                logger.LogWarning(ex, "Couldn't show the achievement toast for {Title}", toast.Title);
            }
        }
    }
}
