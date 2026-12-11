using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Launching;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Core.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public sealed class MemoryPlays : IPlayTracker
{
    public List<Guid> Started { get; } = [];

    public List<Guid> Ended { get; } = [];

    public Task<Guid?> StartAsync(Guid recordId, string? deviceId, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        Started.Add(id);
        return Task.FromResult<Guid?>(id);
    }

    public Task EndAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        Ended.Add(sessionId);
        return Task.CompletedTask;
    }

    public Task<DateTime?> LastEndedAsync(Guid recordId, CancellationToken cancellationToken = default) => Task.FromResult<DateTime?>(null);
}

public sealed class MemoryLineage : ISaveLineageStore
{
    public List<(SaveLineageEntry Entry, string? Note)> Entries { get; } = [];

    public Task<SaveLineageEntry?> HeadAsync(Guid recordId, CancellationToken cancellationToken = default)
        => Task.FromResult(Entries.Count == 0 ? null : Entries[^1].Entry);

    public Task<IReadOnlyList<SaveLineageEntry>> ListAsync(Guid recordId, int max = 50, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SaveLineageEntry>>(Entries.Select(e => e.Entry).ToList());

    public Task<bool> AppendAsync(Guid recordId, SaveLineageEntry entry, string? note = null, CancellationToken cancellationToken = default)
    {
        if (Entries.Count > 0 && Entries[^1].Entry.SaveId == entry.SaveId)
            return Task.FromResult(false);

        Entries.Add((entry, note));
        return Task.FromResult(true);
    }
}

public sealed class ScriptedSaves : ISaveStateReader
{
    public string Fingerprint { get; set; } = "saves:sha256:one";

    public Task<SaveStateSnapshot?> ReadAsync(GameEntity game, string installDirectory, CancellationToken cancellationToken = default)
        => Task.FromResult<SaveStateSnapshot?>(new SaveStateSnapshot(Fingerprint, DateTime.UtcNow, 1));
}

public sealed class RecordingRunner(Action? during = null, Exception? throws = null) : IGameRunner
{
    public List<LaunchPlan> Plans { get; } = [];

    public Task<GameRunResult> RunAsync(LaunchPlan plan, DateTime? lastRunEnded, CancellationToken cancellationToken)
    {
        Plans.Add(plan);
        during?.Invoke();

        if (throws != null)
            throw throws;

        return Task.FromResult(new GameRunResult(0));
    }
}

public sealed class FakeVerifier(VerificationStatus status) : IInstallVerifier
{
    public int Calls { get; private set; }

    public Task<VerificationResult> VerifyAsync(GameEntity game, VerifyOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new VerificationResult(status, "tree:blake3:a", "tree:blake3:b", [], [], ["game.exe"], 0, "x"));
    }
}

public sealed class GameLauncherTests : IDisposable
{
    private readonly TempFolder _game = new();
    private readonly MemoryLibrary _library = new();
    private readonly MemoryPlays _plays = new();
    private readonly MemoryLineage _lineage = new();
    private readonly ScriptedSaves _saves = new();
    private readonly FakeOverlayProvider _overlay = new();
    private readonly StaticOverlayPreferences _preferences = new("fake-overlay");

    public void Dispose() => _game.Dispose();

    private GameLauncher Launcher(IInstallVerifier? verifier = null, IFileModes? modes = null)
        => new(_library, _library, _plays, [_overlay], _preferences, verifier, _lineage, _saves, modes ?? new FakeModes { IsSupported = false });

    private GameEntity Installed(GameState state = GameState.Installed, ProtectionInfo? protection = null, bool steamApi = false)
    {
        _game.File("game.exe", FakeDriver.Pe());

        if (steamApi)
            _game.File("steam_api64.dll", FakeDriver.Pe());

        return _library.Add(CatalogKey.ForSteam(480), "Spacewar", state, _game.Path, "game.exe", protection);
    }

    [Fact]
    public async Task An_installed_game_runs_with_a_session_and_goes_Running_then_Installed()
    {
        var game = Installed();
        GameState? during = null;
        var runner = new RecordingRunner(() => during = _library.Get(game.Id).State);

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id) { DeviceId = "pc" }, runner);

        result.Started.ShouldBeTrue();
        result.Error.ShouldBeNull();
        during.ShouldBe(GameState.Running);
        _library.Get(game.Id).State.ShouldBe(GameState.Installed);
        _plays.Started.Count.ShouldBe(1);
        _plays.Ended.ShouldBe(_plays.Started);
        runner.Plans.ShouldHaveSingleItem().ExecutablePath.ShouldBe(Path.Combine(_game.Path, "game.exe"));
    }

    [Fact]
    public async Task The_session_ends_and_the_state_comes_back_when_the_game_fails_to_start()
    {
        var game = Installed();
        var runner = new RecordingRunner(throws: new InvalidOperationException("no wine"));

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), runner);

        result.Error.ShouldBe("no wine");
        _plays.Ended.ShouldBe(_plays.Started);
        _library.Get(game.Id).State.ShouldBe(GameState.Installed);
    }

    [Fact]
    public async Task A_folder_that_is_gone_blocks_the_launch_and_marks_the_game_Broken()
    {
        var game = _library.Add(CatalogKey.ForSteam(1), "Gone", GameState.Installed, Path.Combine(_game.Path, "nowhere"));

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Started.ShouldBeFalse();
        result.Block!.Kind.ShouldBe(LaunchBlockKind.FolderMissing);
        _library.Get(game.Id).State.ShouldBe(GameState.Broken);
        _plays.Started.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(GameState.Catalog)]
    [InlineData(GameState.Available)]
    [InlineData(GameState.Queued)]
    [InlineData(GameState.Transferring)]
    public async Task A_game_that_is_not_on_disk_is_not_launched(GameState state)
    {
        var game = _library.Add(CatalogKey.ForSteam(2), "Remote", state);

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Started.ShouldBeFalse();
        result.Block.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_running_game_cannot_be_started_twice()
    {
        var game = Installed(GameState.Running);

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Block!.Kind.ShouldBe(LaunchBlockKind.AlreadyRunning);
    }

    [Fact]
    public async Task A_staged_game_needs_the_player_first()
    {
        var game = Installed(GameState.Staged, steamApi: true);

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Started.ShouldBeFalse();
        result.Block!.Kind.ShouldBe(LaunchBlockKind.NeedsSetup);
    }

    [Fact]
    public async Task Configure_and_Play_applies_the_overlay_to_a_safe_staged_game_and_plays()
    {
        var game = Installed(GameState.Staged, steamApi: true);
        var runner = new RecordingRunner();

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id) { ConfigureFirst = true }, runner);

        result.Started.ShouldBeTrue();
        _overlay.Applies.ShouldBe(1);
        _library.Layers[game.Id].ShouldContainKey("fake-overlay");
        _library.Get(game.Id).State.ShouldBe(GameState.Installed);
    }

    [Theory]
    [InlineData("Denuvo", null)]
    [InlineData(null, "EasyAntiCheat")]
    [InlineData(null, "BattlEye")]
    public async Task Configure_and_Play_never_applies_an_overlay_to_a_protected_game(string? drm, string? antiCheat)
    {
        var protection = new ProtectionInfo(drm == null ? [] : [drm], antiCheat == null ? [] : [antiCheat]);
        var game = Installed(GameState.Staged, protection, steamApi: true);

        var blocked = await Launcher().LaunchAsync(new LaunchRequest(game.Id) { ConfigureFirst = true }, new RecordingRunner());

        blocked.Started.ShouldBeFalse();
        blocked.Block!.Message.ShouldContain("Check first");
        _overlay.Plans.ShouldBe(0);
        _overlay.Applies.ShouldBe(0);

        // The way to play it is without an overlay
        var played = await Launcher().LaunchAsync(new LaunchRequest(game.Id) { PlayWithoutOverlay = true }, new RecordingRunner());

        played.Started.ShouldBeTrue();
        _overlay.Applies.ShouldBe(0);
        _library.Layers.ContainsKey(game.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task An_overlay_found_on_a_protected_game_is_taken_off_at_launch()
    {
        var game = Installed(protection: new ProtectionInfo(["Denuvo"], []));
        _overlay.Present = new OverlayManifest { Provider = "fake-overlay" };

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Started.ShouldBeTrue();
        _overlay.Removes.ShouldBe(1);
        _overlay.Applies.ShouldBe(0);
        result.Warnings.ShouldContain(w => w.Contains("overlay off"));
    }

    [Fact]
    public async Task An_overlay_on_a_safe_game_is_refreshed_so_the_players_name_is_in_it()
    {
        var game = Installed(steamApi: true);
        _overlay.Present = new OverlayManifest { Provider = "fake-overlay" };

        await Launcher().LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        _overlay.Applies.ShouldBe(1);
        _overlay.Removes.ShouldBe(0);
    }

    [Fact]
    public async Task Verify_first_warns_on_a_mismatch_and_blocks_when_verification_is_required()
    {
        var game = Installed();
        var verifier = new FakeVerifier(VerificationStatus.Mismatch);

        var warned = await Launcher(verifier).LaunchAsync(new LaunchRequest(game.Id) { VerifyFirst = true }, new RecordingRunner());

        warned.Started.ShouldBeTrue();
        warned.Warnings.ShouldContain(w => w.Contains("fingerprint"));

        var blocked = await Launcher(verifier).LaunchAsync(new LaunchRequest(game.Id) { VerifyFirst = true, RequireVerified = true }, new RecordingRunner());

        blocked.Started.ShouldBeFalse();
        blocked.Block!.Kind.ShouldBe(LaunchBlockKind.VerificationFailed);
    }

    [Fact]
    public async Task The_program_gets_its_execute_bit_back_before_it_runs()
    {
        var game = Installed();
        var modes = new FakeModes();

        var result = await Launcher(modes: modes).LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        result.Warnings.ShouldContain(w => w.Contains("execute permission"));
        (modes.Modes[Path.Combine(_game.Path, "game.exe")] & UnixFileMode.UserExecute).ShouldNotBe((UnixFileMode)0);
    }

    [Fact]
    public async Task The_save_lineage_records_the_state_going_in_and_a_child_coming_out()
    {
        var game = Installed();
        var runner = new RecordingRunner(() => _saves.Fingerprint = "saves:sha256:two");

        var result = await Launcher().LaunchAsync(new LaunchRequest(game.Id) { DeviceId = "deck" }, runner);

        result.Lineage.Count.ShouldBe(2);
        _lineage.Entries[0].Entry.SaveId.ShouldBe("saves:sha256:one");
        _lineage.Entries[0].Entry.ParentSaveId.ShouldBeNull();
        _lineage.Entries[1].Entry.SaveId.ShouldBe("saves:sha256:two");
        _lineage.Entries[1].Entry.ParentSaveId.ShouldBe("saves:sha256:one");
        _lineage.Entries[1].Entry.DeviceId.ShouldBe("deck");
    }

    [Fact]
    public async Task Saves_that_did_not_change_add_nothing_the_second_time()
    {
        var game = Installed();
        var launcher = Launcher();

        await launcher.LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());
        await launcher.LaunchAsync(new LaunchRequest(game.Id), new RecordingRunner());

        _lineage.Entries.Count.ShouldBe(1);
    }
}
