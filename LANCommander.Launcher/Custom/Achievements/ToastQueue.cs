using System;
using System.Collections.Generic;
using System.Linq;

namespace LANCommander.Launcher.Custom.Achievements;

public enum AchievementToastKind
{
    Unlock,
    Milestone,

    /// <summary>Anything else worth a toast (a screenshot saved); <see cref="AchievementToast.Kicker"/> says what.</summary>
    Notice,
}

/// <summary>An unlock or progress milestone to announce.</summary>
public sealed record AchievementToast(string Title, string? Description, string? IconPath)
{
    public AchievementToastKind Kind { get; init; } = AchievementToastKind.Unlock;

    /// <summary>The achievement, so a later toast for it can replace or drop a queued one; null for one-offs.</summary>
    public string? ApiName { get; init; }

    public Guid? GameId { get; init; }

    /// <summary>Milestones: the progress shown on the bar.</summary>
    public int Current { get; init; }

    public int Max { get; init; }

    /// <summary>Milestones: the threshold crossed, in percent.</summary>
    public int MilestonePercent { get; init; }

    /// <summary>The small heading over the title; null for the kind's own.</summary>
    public string? Kicker { get; init; }

    /// <summary>Shows even with toasts turned off (Developer Options' Test Achievement Toast).</summary>
    public bool Force { get; init; }

    public double ProgressPercent => Max > 0 ? Math.Clamp(100.0 * Current / Max, 0, 100) : 0;

    private bool SameAchievement(AchievementToast other)
        => ApiName != null && string.Equals(ApiName, other.ApiName, StringComparison.Ordinal) && GameId == other.GameId;

    internal static bool IsSameAchievement(AchievementToast a, AchievementToast b) => a.SameAchievement(b);
}

/// <summary>
/// The toasts waiting to show, in order. An achievement's newer milestone takes its queued one's place, an unlock
/// drops its queued milestones (and a milestone for an unlock already queued is dropped), and past
/// <see cref="Capacity"/> the oldest milestones go first, so a burst of progress never backs up the unlocks.
/// Not thread-safe; <see cref="AchievementToastService"/> locks around it.
/// </summary>
public sealed class ToastQueue
{
    public const int Capacity = 12;

    private readonly List<AchievementToast> _items = new();

    public int Count => _items.Count;

    public IReadOnlyList<AchievementToast> Items => _items;

    public void Enqueue(AchievementToast toast)
    {
        if (toast.Kind == AchievementToastKind.Milestone)
        {
            if (_items.Any(t => t.Kind == AchievementToastKind.Unlock && AchievementToast.IsSameAchievement(t, toast)))
                return;

            var queued = _items.FindIndex(t => t.Kind == AchievementToastKind.Milestone && AchievementToast.IsSameAchievement(t, toast));

            if (queued >= 0)
            {
                _items[queued] = toast;
                return;
            }
        }
        else
        {
            _items.RemoveAll(t => t.Kind == AchievementToastKind.Milestone && AchievementToast.IsSameAchievement(t, toast));
        }

        _items.Add(toast);

        while (_items.Count > Capacity)
        {
            var oldestMilestone = _items.FindIndex(t => t.Kind == AchievementToastKind.Milestone);
            _items.RemoveAt(oldestMilestone >= 0 ? oldestMilestone : 0);
        }
    }

    public bool TryDequeue(out AchievementToast toast)
    {
        if (_items.Count == 0)
        {
            toast = null!;
            return false;
        }

        toast = _items[0];
        _items.RemoveAt(0);
        return true;
    }
}

/// <summary>When progress toward an achievement is worth a toast.</summary>
public static class ProgressMilestones
{
    /// <summary>
    /// The highest multiple of <paramref name="stepPercent"/> (below 100%, which is the unlock's own toast) that
    /// progress reached going from <paramref name="previous"/> to <paramref name="current"/> of
    /// <paramref name="max"/>; null when it crossed none.
    /// </summary>
    public static int? Crossed(int previous, int current, int max, int stepPercent)
    {
        if (max <= 0 || stepPercent is <= 0 or >= 100 || current <= previous || current >= max)
            return null;

        int? crossed = null;

        for (var threshold = stepPercent; threshold < 100; threshold += stepPercent)
        {
            // Reached once current / max >= threshold%, in integers
            var reachedNow = (long)current * 100 >= (long)threshold * max;
            var reachedBefore = (long)Math.Max(previous, 0) * 100 >= (long)threshold * max;

            if (reachedNow && !reachedBefore)
                crossed = threshold;
        }

        return crossed;
    }
}
