using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public sealed class TransferManagerTests : IDisposable
{
    private static readonly CatalogKey Key = CatalogKey.ForSteam(480);

    private readonly TempFolder _temp = new();
    private readonly MemoryJobStore _jobs = new();
    private readonly MemoryLibrary _library = new();
    private readonly FakeDriver _driver;
    private readonly FakeHasher _hasher = new();
    private readonly FakeOverlayProvider _overlay = new();
    private readonly StaticOverlayPreferences _preferences = new("fake-overlay");
    private TransferManager? _manager;

    public TransferManagerTests() => _driver = new FakeDriver(_library);

    public void Dispose()
    {
        _manager?.Dispose();
        _temp.Dispose();
    }

    private TransferManager Manager(IOverlayProvider? overlay = null)
    {
        var pipeline = PipelineSteps.Default(_library, _library, _library, null, _hasher, [overlay ?? _overlay], _preferences);

        return _manager = new TransferManager(_jobs, _library, _library, _library, [_driver], pipeline,
            new TransferManagerOptions { ProgressSaveInterval = TimeSpan.Zero });
    }

    private TransferRequest Request(string? driver = null, ProtectionInfo? protection = null) => new(
        Key,
        "Spacewar",
        driver ?? "fake",
        Path.Combine(_temp.Path, "Spacewar"),
        TransferKind.Depot,
        "Test tool",
        Metadata: protection == null ? null : GameMetadata.Empty with { Protection = protection });

    private static async Task<TransferJob> RunAsync(TransferManager manager, TransferRequest request)
    {
        var job = await manager.EnqueueAsync(request);
        await manager.WaitAsync(job.Id);
        return (await manager.GetAsync(job.Id))!;
    }

    private static void WriteSteamGame(TransferJob job)
    {
        Directory.CreateDirectory(job.Destination!);
        File.WriteAllBytes(Path.Combine(job.Destination!, "game.exe"), FakeDriver.Pe());
        File.WriteAllBytes(Path.Combine(job.Destination!, "steam_api64.dll"), FakeDriver.Pe());
    }

    [Fact]
    public async Task The_record_and_the_job_exist_before_the_driver_moves_a_byte()
    {
        var manager = Manager();
        var job = await RunAsync(manager, Request());

        var call = _driver.Calls.ShouldHaveSingleItem();
        call.Record.ShouldNotBeNull();
        call.Record!.CatalogKey.ShouldBe(Key);
        call.Record.State.ShouldBe(GameState.Transferring);
        call.Job.RecordId.ShouldBe(call.Record.Id);
        call.Job.RecordCreated.ShouldBeTrue();
        call.Job.Status.ShouldBe(TransferStatus.Running);
        job.RecordId.ShouldBe(call.Record.Id);
    }

    [Fact]
    public async Task A_finished_transfer_walks_Queued_Transferring_Staged_Installed()
    {
        var manager = Manager();
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Completed);
        job.Error.ShouldBeNull();
        job.Steps.All(s => s.Status == TransferStatus.Completed).ShouldBeTrue();

        var states = _library.Transitions.Where(t => t.Id == job.RecordId).Select(t => t.State).ToList();
        states.ShouldBe([GameState.Queued, GameState.Transferring, GameState.Staged, GameState.Installed]);
        _library.Get(job.RecordId!.Value).Install!.Directory.ShouldBe(Path.Combine(_temp.Path, "Spacewar"));
        _library.TreeHashes.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_failing_driver_fails_the_job_and_the_record_goes_back_to_the_catalog()
    {
        _driver.Behaviour = (job, _, _) => Task.FromResult(job with { Status = TransferStatus.Failed, Error = new TransferError("tool.exit", "exit 3") });

        var manager = Manager();
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Failed);
        job.Error!.Code.ShouldBe("tool.exit");
        _library.ByKey(Key)!.State.ShouldBe(GameState.Catalog);
        _library.ByKey(Key)!.Install.ShouldBeNull();
    }

    [Fact]
    public async Task A_driver_that_throws_is_an_error_on_the_job_never_an_exception()
    {
        _driver.Behaviour = (_, _, _) => throw new InvalidOperationException("boom");

        var manager = Manager();
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Failed);
        job.Error!.Code.ShouldBe("driver.exception");
        job.Error.Message.ShouldContain("boom");
    }

    [Fact]
    public async Task A_request_for_a_driver_nobody_registered_is_refused_before_any_record_exists()
    {
        var manager = Manager();

        await Should.ThrowAsync<InvalidOperationException>(() => manager.EnqueueAsync(Request(driver: "nobody.home")));

        _library.ByKey(Key).ShouldBeNull();
        _jobs.Jobs.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tool_driver_key_with_a_suffix_finds_its_driver()
    {
        var manager = Manager();
        var job = await RunAsync(manager, Request(driver: "fake.1234"));

        job.Status.ShouldBe(TransferStatus.Completed);
    }

    [Fact]
    public async Task Cancelling_stops_the_driver_and_puts_the_record_back()
    {
        var started = new TaskCompletionSource();

        _driver.Behaviour = async (job, _, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return job;
        };

        var manager = Manager();
        var queued = await manager.EnqueueAsync(Request());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        (await manager.CancelAsync(queued.Id)).ShouldBeTrue();
        await manager.WaitAsync(queued.Id);

        (await manager.GetAsync(queued.Id))!.Status.ShouldBe(TransferStatus.Cancelled);
        _library.ByKey(Key)!.State.ShouldBe(GameState.Catalog);
    }

    [Fact]
    public async Task Enqueueing_a_game_that_is_already_transferring_returns_the_running_job()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();

        _driver.Behaviour = async (job, _, _) =>
        {
            started.TrySetResult();
            await release.Task;
            Directory.CreateDirectory(job.Destination!);
            File.WriteAllBytes(Path.Combine(job.Destination!, "game.exe"), FakeDriver.Pe());
            return job with { Status = TransferStatus.Completed };
        };

        var manager = Manager();
        var first = await manager.EnqueueAsync(Request());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await manager.EnqueueAsync(Request());

        second.Id.ShouldBe(first.Id);
        _driver.Calls.Count.ShouldBe(1);

        release.SetResult();
        await manager.WaitAsync(first.Id);
    }

    [Fact]
    public async Task A_failed_transfer_resumes_as_another_attempt()
    {
        var fail = true;

        _driver.Behaviour = (job, _, _) =>
        {
            if (fail)
                return Task.FromResult(job with { Status = TransferStatus.Failed, Error = new TransferError("tool.exit", "exit 1") });

            Directory.CreateDirectory(job.Destination!);
            File.WriteAllBytes(Path.Combine(job.Destination!, "game.exe"), FakeDriver.Pe());
            return Task.FromResult(job with { Status = TransferStatus.Completed });
        };

        var manager = Manager();
        var failed = await RunAsync(manager, Request());
        failed.Status.ShouldBe(TransferStatus.Failed);
        failed.CanResume.ShouldBeTrue();

        fail = false;
        (await manager.ResumeAsync(failed.Id)).ShouldNotBeNull();
        await manager.WaitAsync(failed.Id);

        var done = (await manager.GetAsync(failed.Id))!;
        done.Status.ShouldBe(TransferStatus.Completed);
        done.Attempt.ShouldBe(2);
        _library.ByKey(Key)!.State.ShouldBe(GameState.Installed);
    }

    [Fact]
    public async Task A_job_whose_files_arrived_resumes_without_the_driver()
    {
        var folder = Path.Combine(_temp.Path, "Spacewar");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "game.exe"), FakeDriver.Pe());

        var record = (await _library.EnsureRecordAsync(new RecordSeed(Key, "Spacewar", new GameSource(GameSourceKind.Depot, "fake", "", "480")))).Game;
        await _library.SetStateAsync(record.Id, GameState.Queued);

        var job = new TransferJob
        {
            Id = Guid.NewGuid(),
            Kind = TransferKind.Depot,
            Status = TransferStatus.Interrupted,
            CatalogKey = Key,
            RecordId = record.Id,
            Title = "Spacewar",
            DriverKey = "fake",
            Destination = folder,
            Attempt = 1,
            CreatedOn = DateTime.UtcNow,
            Steps = [new("1/2 Downloading", TransferStatus.Completed, 1), new("2/2 Configuring", TransferStatus.Queued)],
        };

        await _jobs.SaveAsync(job);

        var manager = Manager();
        await manager.ResumeAsync(job.Id);
        await manager.WaitAsync(job.Id);

        _driver.Calls.ShouldBeEmpty();
        (await manager.GetAsync(job.Id))!.Status.ShouldBe(TransferStatus.Completed);
        _library.Get(record.Id).State.ShouldBe(GameState.Installed);
    }

    [Fact]
    public async Task After_a_restart_a_running_job_is_interrupted_and_its_record_is_queued_again()
    {
        var record = (await _library.EnsureRecordAsync(new RecordSeed(Key, "Spacewar", new GameSource(GameSourceKind.Depot, "fake", "", "480")))).Game;
        await _library.SetStateAsync(record.Id, GameState.Queued);
        await _library.SetStateAsync(record.Id, GameState.Transferring);

        var job = new TransferJob
        {
            Id = Guid.NewGuid(),
            Kind = TransferKind.Depot,
            Status = TransferStatus.Running,
            CatalogKey = Key,
            RecordId = record.Id,
            Title = "Spacewar",
            DriverKey = "fake",
            Destination = Path.Combine(_temp.Path, "Spacewar"),
            CreatedOn = DateTime.UtcNow,
        };

        await _jobs.SaveAsync(job);

        var manager = Manager();
        var recovered = await manager.RecoverAsync();

        recovered.ShouldHaveSingleItem().Status.ShouldBe(TransferStatus.Interrupted);
        (await manager.GetAsync(job.Id))!.Status.ShouldBe(TransferStatus.Interrupted);
        _library.Get(record.Id).State.ShouldBe(GameState.Queued);
        (await manager.GetAsync(job.Id))!.CanResume.ShouldBeTrue();
        _driver.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_empty_folder_fails_at_register_and_the_record_does_not_claim_files()
    {
        _driver.Behaviour = (job, _, _) =>
        {
            Directory.CreateDirectory(job.Destination!);
            return Task.FromResult(job with { Status = TransferStatus.Completed });
        };

        var manager = Manager();
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Failed);
        job.Error!.Code.ShouldBe("folder.empty");
        _library.ByKey(Key)!.State.ShouldBe(GameState.Catalog);
        _library.ByKey(Key)!.Install.ShouldBeNull();
    }

    [Fact]
    public async Task An_overlay_is_applied_automatically_when_it_is_safe()
    {
        _driver.Behaviour = (job, _, _) =>
        {
            WriteSteamGame(job);
            return Task.FromResult(job with { Status = TransferStatus.Completed });
        };

        var manager = Manager();
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Completed);
        _overlay.Applies.ShouldBe(1);
        _library.Layers[job.RecordId!.Value].ShouldContainKey("fake-overlay");
        _library.Get(job.RecordId.Value).State.ShouldBe(GameState.Installed);
    }

    [Theory]
    [InlineData("Denuvo", null)]
    [InlineData(null, "EasyAntiCheat")]
    [InlineData(null, "BattlEye")]
    public async Task A_game_with_Denuvo_or_a_kernel_anti_cheat_never_gets_an_overlay_and_stays_staged(string? drm, string? antiCheat)
    {
        _driver.Behaviour = (job, _, _) =>
        {
            WriteSteamGame(job);
            return Task.FromResult(job with { Status = TransferStatus.Completed });
        };

        var protection = new ProtectionInfo(drm == null ? [] : [drm], antiCheat == null ? [] : [antiCheat]);
        var manager = Manager();
        var job = await RunAsync(manager, Request(protection: protection));

        _overlay.Plans.ShouldBe(0);
        _overlay.Applies.ShouldBe(0);
        _library.Get(job.RecordId!.Value).State.ShouldBe(GameState.Staged);
        _library.Layers.ContainsKey(job.RecordId.Value).ShouldBeFalse();
    }

    [Fact]
    public async Task A_provider_that_is_not_set_up_leaves_the_game_staged_not_broken()
    {
        _driver.Behaviour = (job, _, _) =>
        {
            WriteSteamGame(job);
            return Task.FromResult(job with { Status = TransferStatus.Completed });
        };

        var manager = Manager(new FakeOverlayProvider(configured: false));
        var job = await RunAsync(manager, Request());

        job.Status.ShouldBe(TransferStatus.Completed);
        _library.Get(job.RecordId!.Value).State.ShouldBe(GameState.Staged);
    }

    [Fact]
    public async Task Discarding_a_job_removes_it()
    {
        _driver.Behaviour = (job, _, _) => Task.FromResult(job with { Status = TransferStatus.Failed, Error = new TransferError("tool.exit", "x") });

        var manager = Manager();
        var failed = await RunAsync(manager, Request());

        (await manager.DiscardAsync(failed.Id)).ShouldBeTrue();
        (await manager.GetAsync(failed.Id)).ShouldBeNull();
    }
}
