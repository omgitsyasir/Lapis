using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Launcher.Custom;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Identity;
using LANCommander.Launcher.Custom.Overlay;
using LANCommander.Launcher.Custom.Overlay.Input;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>Toast queueing and milestones, controller chords and navigation, the overlay shortcut, and runtime env vars.</summary>
public class OverlayInputAndToastTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    // ---- Toasts ----

    [Fact]
    public void ToastsQueueInOrder()
    {
        var queue = new ToastQueue();
        queue.Enqueue(Unlock("A"));
        queue.Enqueue(Unlock("B"));

        Assert.True(queue.TryDequeue(out var first));
        Assert.True(queue.TryDequeue(out var second));
        Assert.False(queue.TryDequeue(out _));
        Assert.Equal(["A", "B"], new[] { first.ApiName, second.ApiName });
    }

    [Fact]
    public void ANewerMilestoneTakesTheQueuedOnesPlace()
    {
        var queue = new ToastQueue();
        queue.Enqueue(Milestone("A", 25));
        queue.Enqueue(Unlock("B"));
        queue.Enqueue(Milestone("A", 50));

        Assert.Equal([("A", 50), ("B", 0)], queue.Items.Select(t => (t.ApiName!, t.MilestonePercent)));
    }

    [Fact]
    public void AnUnlockDropsItsQueuedMilestonesAndLaterOnes()
    {
        var queue = new ToastQueue();
        queue.Enqueue(Milestone("A", 75));
        queue.Enqueue(Milestone("B", 25));
        queue.Enqueue(Unlock("A"));
        queue.Enqueue(Milestone("A", 75));

        Assert.Equal([("B", AchievementToastKind.Milestone), ("A", AchievementToastKind.Unlock)], queue.Items.Select(t => (t.ApiName!, t.Kind)));
    }

    [Fact]
    public void MilestonesForTheSameNameInAnotherGameAreKept()
    {
        var queue = new ToastQueue();
        queue.Enqueue(Milestone("A", 25) with { GameId = Guid.NewGuid() });
        queue.Enqueue(Milestone("A", 50) with { GameId = Guid.NewGuid() });

        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void PastCapacityTheOldestMilestoneGoesFirst()
    {
        var queue = new ToastQueue();
        queue.Enqueue(Unlock("U0"));
        queue.Enqueue(Milestone("M0", 25));

        for (var i = 1; i < ToastQueue.Capacity; i++)
            queue.Enqueue(Unlock($"U{i}"));

        Assert.Equal(ToastQueue.Capacity, queue.Count);
        Assert.DoesNotContain(queue.Items, t => t.ApiName == "M0");
        Assert.All(queue.Items, t => Assert.Equal(AchievementToastKind.Unlock, t.Kind));
    }

    [Theory]
    [InlineData(0, 30, 100, 25, 25)]
    [InlineData(20, 80, 100, 25, 75)] // several crossed: the highest
    [InlineData(25, 30, 100, 25, null)] // already past 25
    [InlineData(70, 100, 100, 25, null)] // complete: the unlock toasts instead
    [InlineData(4, 5, 10, 50, 50)]
    [InlineData(1, 2, 3, 25, 50)] // 2/3 = 66%: crossed 50
    [InlineData(5, 3, 10, 25, null)] // backwards
    [InlineData(0, 5, 0, 25, null)] // no maximum
    [InlineData(0, 9, 100, 10, null)]
    [InlineData(0, 10, 100, 10, 10)]
    public void MilestonesAreTheHighestThresholdCrossed(int previous, int current, int max, int step, int? expected)
        => Assert.Equal(expected, ProgressMilestones.Crossed(previous, current, max, step));

    [Fact]
    public void ToastProgressPercentIsClamped()
    {
        Assert.Equal(50, (Milestone("A", 50) with { Current = 5, Max = 10 }).ProgressPercent);
        Assert.Equal(100, (Milestone("A", 50) with { Current = 15, Max = 10 }).ProgressPercent);
        Assert.Equal(0, Unlock("A").ProgressPercent);
    }

    [Fact]
    public void TheChimeIsAValidWav()
    {
        var wav = ToastChime.Synthesize();

        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
    }

    // ---- Controller chord ----

    [Fact]
    public void GuideTogglesOnPressOnly()
    {
        var chord = new ChordDetector();

        Assert.True(chord.Update(PadButtons.Guide));
        Assert.False(chord.Update(PadButtons.Guide)); // held
        Assert.False(chord.Update(PadButtons.None));
        Assert.True(chord.Update(PadButtons.Guide | PadButtons.A));
    }

    [Fact]
    public void ChordFiresOnceWhenTheLastOfLbRbBackGoesDown()
    {
        var chord = new ChordDetector();

        Assert.False(chord.Update(PadButtons.LeftShoulder));
        Assert.False(chord.Update(PadButtons.LeftShoulder | PadButtons.RightShoulder));
        Assert.True(chord.Update(PadButtons.Chord));
        Assert.False(chord.Update(PadButtons.Chord | PadButtons.A));
        Assert.False(chord.Update(PadButtons.LeftShoulder | PadButtons.RightShoulder));
        Assert.True(chord.Update(PadButtons.Chord));
    }

    [Fact]
    public void DisabledTriggersDoNothingAndResetSwallowsHeldButtons()
    {
        var chord = new ChordDetector();

        Assert.False(chord.Update(PadButtons.Guide, guideEnabled: false));
        Assert.False(chord.Update(PadButtons.Chord, chordEnabled: false));

        chord.Reset(PadButtons.Chord);
        Assert.False(chord.Update(PadButtons.Chord));
    }

    // ---- Controller navigation ----

    [Fact]
    public void ButtonsActOnPress()
    {
        var nav = new PadNavigator();

        Assert.Equal([OverlayNavCommand.Activate], nav.Update(PadButtons.A, 0, 0, T0));
        Assert.Empty(nav.Update(PadButtons.A, 0, 0, T0.AddMilliseconds(16)));
        Assert.Equal([OverlayNavCommand.Back, OverlayNavCommand.ToggleSpoilers], nav.Update(PadButtons.B | PadButtons.Y, 0, 0, T0.AddMilliseconds(32)));
    }

    [Fact]
    public void HeldDirectionsRepeatAfterADelay()
    {
        var nav = new PadNavigator();

        Assert.Equal([OverlayNavCommand.Down], nav.Update(PadButtons.DPadDown, 0, 0, T0));
        Assert.Empty(nav.Update(PadButtons.DPadDown, 0, 0, T0 + PadNavigator.RepeatDelay - TimeSpan.FromMilliseconds(1)));
        Assert.Equal([OverlayNavCommand.Down], nav.Update(PadButtons.DPadDown, 0, 0, T0 + PadNavigator.RepeatDelay));
        Assert.Empty(nav.Update(PadButtons.DPadDown, 0, 0, T0 + PadNavigator.RepeatDelay + TimeSpan.FromMilliseconds(50)));
        Assert.Equal([OverlayNavCommand.Down], nav.Update(PadButtons.DPadDown, 0, 0, T0 + PadNavigator.RepeatDelay + PadNavigator.RepeatInterval));
        Assert.Empty(nav.Update(PadButtons.None, 0, 0, T0 + TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(0f, 0.9f, OverlayNavCommand.Up)]
    [InlineData(0f, -0.9f, OverlayNavCommand.Down)]
    [InlineData(-0.8f, 0.2f, OverlayNavCommand.Left)]
    [InlineData(0.8f, -0.3f, OverlayNavCommand.Right)]
    public void TheLeftStickMovesPastTheThreshold(float x, float y, OverlayNavCommand expected)
    {
        var nav = new PadNavigator();

        Assert.Empty(nav.Update(PadButtons.None, x * 0.4f, y * 0.4f, T0));
        Assert.Equal([expected], nav.Update(PadButtons.None, x, y, T0.AddMilliseconds(16)));
    }

    [Fact]
    public void ShouldersSwitchTabsWhenLetGo()
    {
        var nav = new PadNavigator();

        Assert.Empty(nav.Update(PadButtons.RightShoulder, 0, 0, T0));
        Assert.Equal([OverlayNavCommand.NextTab], nav.Update(PadButtons.None, 0, 0, T0.AddMilliseconds(100)));
        Assert.Empty(nav.Update(PadButtons.LeftShoulder, 0, 0, T0.AddMilliseconds(200)));
        Assert.Equal([OverlayNavCommand.PreviousTab], nav.Update(PadButtons.None, 0, 0, T0.AddMilliseconds(300)));
    }

    [Fact]
    public void TheCloseChordDoesNotAlsoSwitchTabs()
    {
        var nav = new PadNavigator();

        nav.Update(PadButtons.LeftShoulder, 0, 0, T0);
        nav.Update(PadButtons.LeftShoulder | PadButtons.RightShoulder, 0, 0, T0.AddMilliseconds(30));
        nav.Update(PadButtons.Chord, 0, 0, T0.AddMilliseconds(60));
        nav.Update(PadButtons.RightShoulder, 0, 0, T0.AddMilliseconds(90));

        Assert.Empty(nav.Update(PadButtons.None, 0, 0, T0.AddMilliseconds(120)));
    }

    [Fact]
    public void ResetIgnoresButtonsHeldWhenTheDrawerOpened()
    {
        var nav = new PadNavigator();
        nav.Reset(PadButtons.Chord | PadButtons.A);

        Assert.Empty(nav.Update(PadButtons.Chord | PadButtons.A, 0, 0, T0));
        Assert.Empty(nav.Update(PadButtons.None, 0, 0, T0.AddMilliseconds(16)));
        Assert.Equal([OverlayNavCommand.Activate], nav.Update(PadButtons.A, 0, 0, T0.AddMilliseconds(32)));
    }

    // ---- Shortcut ----

    [Theory]
    [InlineData("Shift+Tab", HotkeyModifiers.Shift, "Tab", "Shift+Tab")]
    [InlineData(" ctrl + alt + o ", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, "O", "Ctrl+Alt+O")]
    [InlineData("F10", HotkeyModifiers.None, "F10", "F10")]
    [InlineData("Super+`", HotkeyModifiers.Meta, "Backquote", "Win+Backquote")]
    [InlineData("Control+Shift+PgUp", HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, "PageUp", "Ctrl+Shift+PageUp")]
    public void ShortcutsParse(string text, HotkeyModifiers modifiers, string key, string normalised)
    {
        Assert.True(OverlayHotkey.TryParse(text, out var hotkey));
        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(key, hotkey.Key);
        Assert.Equal(normalised, hotkey.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")] // a bare letter would fire while typing
    [InlineData("Shift+")]
    [InlineData("Shift")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+A+B")]
    public void BadShortcutsAreRefused(string text) => Assert.False(OverlayHotkey.TryParse(text, out _));

    [Fact]
    public void ShortcutKeysMapToEachPlatformsCodes()
    {
        Assert.Equal((0x09, 15), (OverlayHotkey.Default.WindowsVirtualKey, OverlayHotkey.Default.LinuxKeyCode));
        Assert.True(OverlayHotkey.TryParse("Ctrl+O", out var o));
        Assert.Equal(('O', 24), (o.WindowsVirtualKey, o.LinuxKeyCode));
        Assert.True(OverlayHotkey.TryParse("Alt+F12", out var f12));
        Assert.Equal((0x7B, 88), (f12.WindowsVirtualKey, f12.LinuxKeyCode));
        Assert.True(OverlayHotkey.TryParse("Alt+0", out var zero));
        Assert.Equal(('0', 11), (zero.WindowsVirtualKey, zero.LinuxKeyCode));
    }

    [Fact]
    public void ShortcutsMatchExactModifiers()
    {
        var hotkey = OverlayHotkey.Default;

        Assert.True(hotkey.Matches(HotkeyModifiers.Shift, keyDown: true));
        Assert.False(hotkey.Matches(HotkeyModifiers.Shift, keyDown: false));
        Assert.False(hotkey.Matches(HotkeyModifiers.Shift | HotkeyModifiers.Ctrl, keyDown: true));
        Assert.False(hotkey.Matches(HotkeyModifiers.None, keyDown: true));
    }

    // ---- Input service ----

    [Fact]
    public void InputServiceTogglesOnceForTheShortcutGuideAndChord()
    {
        var options = new LapisOverlayOptions();
        var backend = new FakeBackend();
        var service = new OverlayInputService(options, NullLogger<OverlayInputService>.Instance, () => backend);
        var toggles = 0;
        service.ToggleRequested += () => toggles++;

        backend.Hotkey = true;
        service.Tick(backend, T0);
        service.Tick(backend, T0.AddMilliseconds(16)); // held
        backend.Hotkey = false;
        service.Tick(backend, T0.AddMilliseconds(32));
        Assert.Equal(1, toggles);

        backend.Buttons = PadButtons.Guide;
        service.Tick(backend, T0.AddMilliseconds(48));
        backend.Buttons = PadButtons.None;
        service.Tick(backend, T0.AddMilliseconds(64));
        backend.Buttons = PadButtons.Chord;
        service.Tick(backend, T0.AddMilliseconds(80));
        Assert.Equal(3, toggles);

        options.OverlayEnabled = false;
        backend.Buttons = PadButtons.None;
        service.Tick(backend, T0.AddMilliseconds(96));
        backend.Buttons = PadButtons.Guide;
        backend.Hotkey = true;
        service.Tick(backend, T0.AddMilliseconds(112));
        Assert.Equal(3, toggles);
    }

    [Fact]
    public void ControllersNavigateOnlyWhileTheDrawerIsOpen()
    {
        var backend = new FakeBackend();
        var service = new OverlayInputService(new LapisOverlayOptions(), NullLogger<OverlayInputService>.Instance, () => backend);
        var commands = new List<OverlayNavCommand>();
        service.Navigate += commands.Add;

        backend.Buttons = PadButtons.A;
        service.Tick(backend, T0);
        Assert.Empty(commands);

        service.DrawerOpen = true; // A is still held: it doesn't count
        service.Tick(backend, T0.AddMilliseconds(16));
        backend.Buttons = PadButtons.None;
        service.Tick(backend, T0.AddMilliseconds(32));
        backend.Buttons = PadButtons.DPadDown;
        service.Tick(backend, T0.AddMilliseconds(48));

        Assert.Equal([OverlayNavCommand.Down], commands);
        Assert.Single(service.Controllers);
    }

    // ---- Runtime overrides and environment ----

    [Fact]
    public void RuntimeEnvironmentFollowsDefaultsThenTheGame()
    {
        using var temp = new TempStore();
        var overrides = new LapisRuntimeOverrides(temp.Store);
        var gameId = Guid.NewGuid();

        Assert.Equal(new Dictionary<string, string>
        {
            ["LAPIS_PRIMARY_CONTROLLER"] = "0",
            ["LAPIS_ISOLATE_CONTROLLER"] = "0",
            ["LAPIS_UNLOCK_ALL_DLC"] = "1",
        }, overrides.GetEnvironment(gameId));

        overrides.SaveDefaults(new GameRuntimeSettings(1, true, true));
        overrides.SaveOverride(gameId, new GameRuntimeOverride(3, null, false));

        Assert.Equal(new GameRuntimeSettings(3, true, false), overrides.Resolve(gameId));
        Assert.Equal(new GameRuntimeSettings(1, true, true), overrides.Resolve(Guid.NewGuid()));

        overrides.SaveOverride(gameId, GameRuntimeOverride.None);
        Assert.Equal(GameRuntimeOverride.None, overrides.GetOverride(gameId));
        Assert.Equal("1", overrides.GetEnvironment(gameId)["LAPIS_PRIMARY_CONTROLLER"]);
    }

    [Fact]
    public async Task ProcessStarterInjectsRuntimeSettingsBesideTheProfileAndIdentity()
    {
        using var temp = new TempStore();
        var gameId = Guid.NewGuid();
        var overrides = new LapisRuntimeOverrides(temp.Store);
        overrides.SaveOverride(gameId, new GameRuntimeOverride(2, true, null));
        var identity = new LapisPlayerIdentity(new ServiceCollection().BuildServiceProvider(), temp.Store);

        var startInfo = new ProcessStartInfo(OperatingSystem.IsWindows() ? "game.exe" : "/games/x/game");
        var starter = new LANCommander.Launcher.Custom.Bridges.BridgeEnvironmentProcessStarter(null,
            BridgeRuntimeTestAccess.WithEnvironment(gameId, new() { ["LAPIS_GAME_ID"] = "42", ["LAPIS_UNLOCK_ALL_DLC"] = "from-profile" }),
            NullLogger<LANCommander.Launcher.Custom.Bridges.BridgeEnvironmentProcessStarter>.Instance, identity: identity, runtimeOverrides: overrides);

        await starter.StartAsync(new GameProcessStartContext(startInfo, gameId, "", null!, null!), CancellationToken.None);

        Assert.Equal("42", startInfo.Environment["LAPIS_GAME_ID"]);
        Assert.Equal("2", startInfo.Environment["LAPIS_PRIMARY_CONTROLLER"]);
        Assert.Equal("1", startInfo.Environment["LAPIS_ISOLATE_CONTROLLER"]);
        Assert.Equal("1", startInfo.Environment["LAPIS_UNLOCK_ALL_DLC"]); // the runtime setting wins over the profile's
        Assert.Equal(LapisPlayerIdentity.DefaultSteamId, startInfo.Environment["LAPIS_STEAM_ID"]);
    }

    [Fact]
    public void OverlayOptionsPersist()
    {
        using var temp = new TempStore();
        var options = new LapisOverlayOptions(temp.Store)
        {
            ToastCorner = ToastCorner.TopRight,
            ToastDurationSeconds = 8,
            MilestoneStepPercent = 50,
            ToastSound = false,
            Hotkey = "Ctrl+F1",
            ControllerChord = false,
        };

        var reloaded = new LapisOverlayOptions(temp.Store);

        Assert.Equal(ToastCorner.TopRight, reloaded.ToastCorner);
        Assert.Equal(TimeSpan.FromSeconds(8), reloaded.ToastDuration);
        Assert.Equal(50, reloaded.MilestoneStepPercent);
        Assert.False(reloaded.ToastSound);
        Assert.Equal("Ctrl+F1", reloaded.ParsedHotkey.ToString());
        Assert.False(reloaded.ControllerChord);
        Assert.True(reloaded.GuideButton);
        _ = options;
    }

    // ---- Drawer ----

    [Fact]
    public void AchievementFilterAndSpoilers()
    {
        var unlocked = Item("WIN", "Winner", unlocked: true);
        var progressing = Item("KILLS", "Hunter", current: 5, max: 10);
        var locked = Item("SECRET", "The Twist", hidden: true);

        Assert.True(OverlayAchievementsViewModel.Matches(unlocked, OverlayAchievementFilter.Unlocked, null));
        Assert.False(OverlayAchievementsViewModel.Matches(locked, OverlayAchievementFilter.Unlocked, null));
        Assert.True(OverlayAchievementsViewModel.Matches(progressing, OverlayAchievementFilter.InProgress, null));
        Assert.False(OverlayAchievementsViewModel.Matches(locked, OverlayAchievementFilter.InProgress, null));
        Assert.True(OverlayAchievementsViewModel.Matches(locked, OverlayAchievementFilter.Locked, null));
        Assert.True(OverlayAchievementsViewModel.Matches(progressing, OverlayAchievementFilter.All, "hun"));

        // A secret can't be found by its name until spoilers are shown
        Assert.False(OverlayAchievementsViewModel.Matches(locked, OverlayAchievementFilter.All, "twist"));
        locked.SetRevealSecret(true);
        Assert.Equal("The Twist", locked.DisplayName);
        Assert.True(OverlayAchievementsViewModel.Matches(locked, OverlayAchievementFilter.All, "twist"));
        locked.SetRevealSecret(false);
        Assert.True(locked.IsSecret);
    }

    [Fact]
    public void DirectionalFocusPicksTheNearestControlThatWay()
    {
        var current = new Rect(0, 100, 200, 40);

        var below = OverlayDrawerWindow.Score(current, new Rect(0, 150, 200, 40), OverlayNavCommand.Down);
        var belowAside = OverlayDrawerWindow.Score(current, new Rect(300, 150, 200, 40), OverlayNavCommand.Down);
        var farBelow = OverlayDrawerWindow.Score(current, new Rect(0, 400, 200, 40), OverlayNavCommand.Down);

        Assert.True(below < belowAside && below < farBelow);
        Assert.Null(OverlayDrawerWindow.Score(current, new Rect(0, 20, 200, 40), OverlayNavCommand.Down));
        Assert.NotNull(OverlayDrawerWindow.Score(current, new Rect(0, 20, 200, 40), OverlayNavCommand.Up));
        Assert.NotNull(OverlayDrawerWindow.Score(current, new Rect(220, 100, 80, 40), OverlayNavCommand.Right));
        Assert.Null(OverlayDrawerWindow.Score(current, new Rect(220, 300, 80, 40), OverlayNavCommand.Right)); // another row
    }

    private static AchievementItemViewModel Item(string apiName, string name, bool unlocked = false, bool hidden = false, int current = 0, int max = 0)
        => new(new AchievementInfo { Id = Guid.NewGuid(), ApiName = apiName, DisplayName = name, Unlocked = unlocked, Hidden = hidden, CurrentProgress = current, MaxProgress = max }, null);

    private static AchievementToast Unlock(string apiName) => new(apiName, null, null) { ApiName = apiName };

    private static AchievementToast Milestone(string apiName, int percent)
        => new(apiName, null, null) { ApiName = apiName, Kind = AchievementToastKind.Milestone, MilestonePercent = percent, Current = percent, Max = 100 };

    private sealed class FakeBackend : IOverlayInputBackend
    {
        public PadButtons Buttons { get; set; }

        public bool Hotkey { get; set; }

        public string Description => "fake";

        public IReadOnlyList<PadState> PollPads() => [new PadState(0, "Pad", Buttons, 0, 0)];

        public bool IsHotkeyDown(OverlayHotkey hotkey) => Hotkey;

        public void Dispose()
        {
        }
    }

    private sealed class TempStore : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lapis-test-{Guid.NewGuid():N}");

        public TempStore()
        {
            Directory.CreateDirectory(_directory);
            Store = new LapisStore(Path.Combine(_directory, "lapis.db"));
        }

        public LapisStore Store { get; }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
