using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Custom;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>Achievement progress in the launcher: mapping, the local store's monotonic merge, batched sending and state.sync.</summary>
public class AchievementProgressTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<string, string> NoMappings = new();

    [Fact]
    public void ProgressMessagesAreProgressNotUnlocks()
    {
        const string stream = """
            {"v":2,"type":"session.start"}
            {"v":2,"type":"achievement.progress","data":{"apiName":"ACH_KILLS","current":12,"max":50}}
            {"type":"achievement.progress","apiName":"ACH_FLAT","currentProgress":"3","maxProgress":10,"updatedAt":1700000000}
            {"apiName":"ACH_WIN","unlockedAt":1700000000}
            """;
        var notes = new List<string>();

        var unlocks = BridgePayloadMapper.MapAchievementUnlocks(stream, NoMappings, Now, notes.Add);
        var progress = BridgePayloadMapper.MapAchievementProgress(stream, NoMappings, Now);

        Assert.Equal(["ACH_WIN"], unlocks.Select(u => u.ApiName));
        // No skip notes for protocol or progress messages
        Assert.DoesNotContain(notes, n => n.Contains("skipped") || n.Contains("ignored"));

        Assert.Equal(
            [new BridgeAchievementProgress("ACH_KILLS", 12, 50, Now), new BridgeAchievementProgress("ACH_FLAT", 3, 10, DateTime.UnixEpoch.AddSeconds(1700000000))],
            progress);
    }

    [Fact]
    public void SingleProgressMessageWithTopLevelApiNameIsNeverAnUnlock()
    {
        const string message = """{"type":"achievement.progress","apiName":"ACH_KILLS","current":50,"max":50}""";

        Assert.Empty(BridgePayloadMapper.MapAchievementUnlocks(message, NoMappings, Now));
        Assert.Equal(50, Assert.Single(BridgePayloadMapper.MapAchievementProgress(message, NoMappings, Now)).Current);
    }

    [Fact]
    public void EmulatorFilesCarryProgress()
    {
        const string goldberg = """
            { "ACH_KILLS": { "earned": false, "earned_time": 0, "progress": 7, "max_progress": 20 },
              "ACH_WIN": { "earned": true, "earned_time": 1700000000 } }
            """;
        const string ini = "[ACH_KILLS]\nAchieved=0\nCurProgress=4\nMaxProgress=10\n[ACH_WIN]\nAchieved=1\nCurProgress=0\nMaxProgress=0\n";

        Assert.Equal([new BridgeAchievementProgress("ACH_KILLS", 7, 20, Now)], BridgePayloadMapper.MapAchievementProgress(goldberg, NoMappings, Now));
        Assert.Equal([new BridgeAchievementProgress("ACH_KILLS", 4, 10, Now)], BridgePayloadMapper.MapAchievementProgress(ini, NoMappings, Now));
        Assert.Equal(["ACH_WIN"], BridgePayloadMapper.MapAchievementUnlocks(goldberg, NoMappings, Now).Select(u => u.ApiName));
    }

    [Fact]
    public void StoreMergesMonotonicallyAndKeepsOnePendingRowPerAchievement()
    {
        using var store = new TempStore();
        var user = Guid.NewGuid();
        var game = Guid.NewGuid();

        AchievementProgressRecord Report(int current, int max = 0) => new(user, game, "ACH_KILLS", current, max, Now);

        Assert.True(store.Store.MergeProgress(Report(12, 50)).Changed);
        Assert.True(store.Store.MergeProgress(Report(18)).Changed);

        // An older, lower report (another PC, a replayed file) changes nothing
        var (stored, changed) = store.Store.MergeProgress(Report(5));
        Assert.False(changed);
        Assert.Equal((18, 50), (stored.CurrentProgress, stored.MaxProgress));

        // Clamped to the maximum
        Assert.Equal(50, store.Store.MergeProgress(Report(80)).Stored.CurrentProgress);

        var pending = Assert.Single(store.Store.GetProgress(user, pendingOnly: true));
        Assert.Equal((50, 50, true), (pending.CurrentProgress, pending.MaxProgress, pending.Pending));
    }

    [Fact]
    public void SentProgressStaysPendingWhenItMovedOnDuringTheSend()
    {
        using var store = new TempStore();
        var user = Guid.NewGuid();
        var gameA = Guid.NewGuid();
        var gameB = Guid.NewGuid();

        store.Store.MergeProgress(new AchievementProgressRecord(user, gameA, "A", 1, 10, Now));
        store.Store.MergeProgress(new AchievementProgressRecord(user, gameB, "B", 1, 10, Now));

        var batch = store.Store.GetProgress(user, pendingOnly: true);
        Assert.Equal(2, batch.Count);

        // B moves while the batch is in flight
        store.Store.MergeProgress(new AchievementProgressRecord(user, gameB, "B", 2, 10, Now));
        store.Store.MarkProgressSent(batch);

        var left = Assert.Single(store.Store.GetProgress(user, pendingOnly: true));
        Assert.Equal(("B", 2), (left.ApiName, left.CurrentProgress));

        // Sent progress is still read for display
        Assert.Equal(2, store.Store.GetProgress(user).Count);
    }

    [Fact]
    public async Task ProgressSendsAreCoalescedIntoOneBatchPerWindow()
    {
        var flushes = 0;
        var flushed = new SemaphoreSlim(0);

        using var trigger = new CoalescingTrigger(TimeSpan.FromMilliseconds(150), () =>
        {
            Interlocked.Increment(ref flushes);
            flushed.Release();
            return Task.CompletedTask;
        });

        for (var i = 0; i < 20; i++)
            trigger.Trigger();

        Assert.True(trigger.IsScheduled);
        Assert.True(await flushed.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(300);
        Assert.Equal(1, flushes);
        Assert.False(trigger.IsScheduled);

        // A report after the window opens the next one
        trigger.Trigger();
        Assert.True(await flushed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, flushes);
    }

    [Fact]
    public void StateSyncCarriesProgressOfLockedAchievements()
    {
        var json = BridgeMessages.CreateStateSync(["ACH_WIN"], new Dictionary<string, (int, int)>
        {
            ["ACH_KILLS"] = (12, 50),
            ["ACH_WIN"] = (1, 1),
        });

        var sync = JsonNode.Parse(json)!.AsObject();

        Assert.Equal(2, sync["v"]!.GetValue<int>());
        Assert.Equal("state.sync", sync["type"]!.GetValue<string>());
        Assert.Equal(["ACH_WIN"], sync["unlocked"]!.AsArray().Select(n => n!.GetValue<string>()));

        // Unlocked achievements are in "unlocked" only
        var progress = sync["progress"]!.AsObject();
        Assert.Equal(["ACH_KILLS"], progress.Select(p => p.Key));
        Assert.Equal(12, progress["ACH_KILLS"]!["current"]!.GetValue<int>());
        Assert.Equal(50, progress["ACH_KILLS"]!["max"]!.GetValue<int>());

        // Without progress, an empty object: older games ignore it, newer ones need not check for it
        Assert.Empty(JsonNode.Parse(BridgeMessages.CreateStateSync([]))!["progress"]!.AsObject());
    }

    private sealed class TempStore : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"lapis-store-{Guid.NewGuid():N}.db");

        public TempStore() => Store = new LapisStore(_path);

        public LapisStore Store { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();

            foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
