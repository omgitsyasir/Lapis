using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Lapis.Launcher.Records.Tests;

/// <summary>The Phase 2 parts of records.db: the registrar the transfer manager writes through, save lineage and jobs.</summary>
public class TransferAndLineageTests : IAsyncLifetime
{
    private static readonly CatalogKey Key = CatalogKey.ForSteam(480);

    private readonly RecordsFixture _fixture = new();
    private GameRecordRegistrar _registrar = null!;
    private RecordCatalogService _catalog = null!;

    public async Task InitializeAsync()
    {
        await _fixture.Store.MigrateAsync();
        _registrar = new GameRecordRegistrar(_fixture.Contexts, _fixture.Store);
        _catalog = new RecordCatalogService(_fixture.Contexts);
    }

    public Task DisposeAsync() => _fixture.DisposeAsync().AsTask();

    private static RecordSeed Seed(string driver = "depot.tool1") => new(Key, "Spacewar", new GameSource(GameSourceKind.Depot, driver, "", "480", "Tool"));

    [Fact]
    public async Task Ensuring_a_record_makes_it_first_and_finds_it_again()
    {
        var first = await _registrar.EnsureRecordAsync(Seed());
        var again = await _registrar.EnsureRecordAsync(Seed());

        first.Created.ShouldBeTrue();
        again.Created.ShouldBeFalse();
        again.Game.Id.ShouldBe(first.Game.Id);
        first.Game.CatalogKey.ShouldBe(Key);

        (await _catalog.ResolveAsync(Key))!.Id.ShouldBe(first.Game.Id);
    }

    [Fact]
    public async Task The_state_machine_is_enforced_where_it_is_written()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;

        (await _registrar.SetStateAsync(game.Id, GameState.Running)).Applied.ShouldBeFalse();
        (await _registrar.SetStateAsync(game.Id, GameState.Queued)).Applied.ShouldBeTrue();
        (await _registrar.SetStateAsync(game.Id, GameState.Transferring)).Applied.ShouldBeTrue();

        (await _catalog.GetAsync(game.Id))!.State.ShouldBe(GameState.Transferring);
    }

    [Fact]
    public async Task A_registered_install_is_the_base_layer_and_Staged_then_Installed_shows_in_the_catalog()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        var folder = _fixture.InstallFolder("Spacewar");

        await _registrar.SetStateAsync(game.Id, GameState.Queued);
        await _registrar.SetStateAsync(game.Id, GameState.Transferring);
        await _registrar.RegisterInstallAsync(game.Id, new InstallRegistration(folder, "1.0", "game.exe"));
        await _registrar.SetStateAsync(game.Id, GameState.Staged, "needs setup");

        var staged = (await _catalog.GetAsync(game.Id))!;
        staged.State.ShouldBe(GameState.Staged);
        staged.StateDetail.ShouldBe("needs setup");
        staged.Install!.Directory.ShouldBe(folder);
        staged.Install.ExecutablePath.ShouldBe("game.exe");

        await _registrar.SetStateAsync(game.Id, GameState.Installed);
        (await _catalog.GetAsync(game.Id))!.State.ShouldBe(GameState.Installed);
    }

    [Fact]
    public async Task The_base_tree_hash_is_kept_only_while_the_base_is_still_at_that_folder()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        var folder = _fixture.InstallFolder("Spacewar");
        await _registrar.RegisterInstallAsync(game.Id, new InstallRegistration(folder));
        var hash = "tree:blake3:" + new string('b', 64);

        (await _registrar.SetBaseTreeHashAsync(game.Id, folder, hash)).ShouldBeTrue();
        (await _registrar.SetBaseTreeHashAsync(game.Id, Path.Combine(folder, "elsewhere"), "tree:blake3:" + new string('c', 64))).ShouldBeFalse();

        (await _catalog.GetAsync(game.Id))!.Install!.TreeHash.ShouldBe(hash);
    }

    [Fact]
    public async Task An_overlay_is_its_own_layer_with_its_own_hash_and_the_base_hash_is_untouched()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        var folder = _fixture.InstallFolder("Spacewar");
        var baseHash = "tree:blake3:" + new string('b', 64);

        await _registrar.RegisterInstallAsync(game.Id, new InstallRegistration(folder));
        await _registrar.SetBaseTreeHashAsync(game.Id, folder, baseHash);
        await _registrar.SetOverlayLayerAsync(game.Id, "lapis-gbe", new OverlayLayerRecord("lapis-gbe", folder, "1.0", "overlay:sha256:abc"));

        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            var record = await context.GameRecords.Include(r => r.Layers).SingleAsync(r => r.Id == game.Id);
            record.Layers.Single(l => l.Kind == GameLayerKind.Base).TreeHash.ShouldBe(baseHash);
            record.Layers.Single(l => l.Kind == GameLayerKind.Overlay).TreeHash.ShouldBe("overlay:sha256:abc");
        }

        await _registrar.SetOverlayLayerAsync(game.Id, "lapis-gbe", null);

        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            var record = await context.GameRecords.Include(r => r.Layers).SingleAsync(r => r.Id == game.Id);
            record.Layers.ShouldContain(l => l.Kind == GameLayerKind.Base);
            record.Layers.ShouldNotContain(l => l.Kind == GameLayerKind.Overlay);
        }
    }

    [Fact]
    public async Task Reverting_a_transfer_deletes_a_record_it_made_and_nothing_else_held()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        await _registrar.SetStateAsync(game.Id, GameState.Queued);

        (await _registrar.RevertAsync(game.Id, deleteIfEmpty: true)).ShouldBe(GameState.Catalog);

        (await _catalog.GetAsync(game.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task Reverting_keeps_a_record_that_has_files_and_puts_it_back_where_it_was()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        await _registrar.RegisterInstallAsync(game.Id, new InstallRegistration(_fixture.InstallFolder("Spacewar")));
        await _registrar.SetStateAsync(game.Id, GameState.Installed);
        await _registrar.SetStateAsync(game.Id, GameState.Queued);

        (await _registrar.RevertAsync(game.Id, deleteIfEmpty: true, GameState.Installed)).ShouldBe(GameState.Installed);

        (await _catalog.GetAsync(game.Id))!.State.ShouldBe(GameState.Installed);
    }

    [Fact]
    public async Task After_a_restart_a_Transferring_record_is_Queued_again()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        await _registrar.SetStateAsync(game.Id, GameState.Queued);
        await _registrar.SetStateAsync(game.Id, GameState.Transferring);

        (await _registrar.RecoverInterruptedAsync([game.Id])).ShouldBe(1);

        (await _catalog.GetAsync(game.Id))!.State.ShouldBe(GameState.Queued);
    }

    [Fact]
    public async Task A_job_keeps_the_fields_the_manager_resumes_from()
    {
        var jobs = new TransferJobStore(_fixture.Contexts, _fixture.Store);
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;

        var job = new TransferJob
        {
            Id = Guid.NewGuid(),
            Kind = TransferKind.Depot,
            Status = TransferStatus.Running,
            CatalogKey = Key,
            RecordId = game.Id,
            Title = "Spacewar",
            DriverKey = "depot.tool1",
            Destination = _fixture.InstallFolder("Spacewar"),
            RecordCreated = true,
            PreviousState = GameState.Installed,
            Attempt = 2,
            Steps = [new("1/2 Downloading", TransferStatus.Completed, 1), new("2/2 Configuring", TransferStatus.Running, 0.5)],
            LogTail = ["a", "b"],
            Error = new TransferError("tool.exit", "bad", Retryable: false, Action: "Check it"),
            DriverState = "{\"x\":1}",
            CreatedOn = DateTime.UtcNow,
            UpdatedOn = DateTime.UtcNow,
        };

        await jobs.SaveAsync(job);
        var back = (await jobs.GetAsync(job.Id))!;

        back.RecordCreated.ShouldBeTrue();
        back.PreviousState.ShouldBe(GameState.Installed);
        back.Attempt.ShouldBe(2);
        back.Kind.ShouldBe(TransferKind.Depot);
        back.DownloadCompleted.ShouldBeTrue();
        back.Steps.Count.ShouldBe(2);
        back.Error!.Code.ShouldBe("tool.exit");
        back.Error.Retryable.ShouldBeFalse();
        back.LogTail.ShouldBe(["a", "b"]);
        back.DriverState.ShouldBe("{\"x\":1}");
    }

    [Fact]
    public async Task Marking_interrupted_leaves_finished_jobs_alone_and_replacing_one_kind_leaves_the_other()
    {
        var jobs = new TransferJobStore(_fixture.Contexts, _fixture.Store);

        TransferJob Make(TransferKind kind, TransferStatus status) => new()
        {
            Id = Guid.NewGuid(), Kind = kind, Status = status, CatalogKey = Key, Title = "t", DriverKey = "d", CreatedOn = DateTime.UtcNow, UpdatedOn = DateTime.UtcNow,
        };

        var running = Make(TransferKind.Depot, TransferStatus.Running);
        var done = Make(TransferKind.Depot, TransferStatus.Completed);
        var legacy = Make(TransferKind.ToolRun, TransferStatus.Completed);

        foreach (var job in new[] { running, done, legacy })
            await jobs.SaveAsync(job);

        (await jobs.MarkInterruptedAsync()).ShouldBe(1);
        (await jobs.GetAsync(running.Id))!.Status.ShouldBe(TransferStatus.Interrupted);
        (await jobs.GetAsync(done.Id))!.Status.ShouldBe(TransferStatus.Completed);

        // The older runner rewrites its whole list: the manager's jobs aren't in it
        await jobs.ReplaceAsync(TransferKind.ToolRun, []);

        (await jobs.GetAsync(legacy.Id)).ShouldBeNull();
        (await jobs.GetAsync(done.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Save_lineage_is_append_only_and_skips_the_same_head()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        var lineage = new SaveLineageStore(_fixture.Contexts, _fixture.Store);
        var t = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

        (await lineage.AppendAsync(game.Id, new SaveLineageEntry("local", "saves:sha256:one", null, "pc", t), "first seen")).ShouldBeTrue();
        (await lineage.AppendAsync(game.Id, new SaveLineageEntry("local", "saves:sha256:one", null, "pc", t))).ShouldBeFalse();
        (await lineage.AppendAsync(game.Id, new SaveLineageEntry("local", "saves:sha256:two", "saves:sha256:one", "deck", t.AddHours(1)))).ShouldBeTrue();

        (await lineage.HeadAsync(game.Id))!.SaveId.ShouldBe("saves:sha256:two");

        var list = await lineage.ListAsync(game.Id);
        list.Count.ShouldBe(2);
        list.Select(e => e.SaveId).ShouldBe(["saves:sha256:two", "saves:sha256:one"], ignoreOrder: true);
        list.Single(e => e.SaveId == "saves:sha256:two").ParentSaveId.ShouldBe("saves:sha256:one");
        list.Single(e => e.SaveId == "saves:sha256:two").DeviceId.ShouldBe("deck");
    }

    [Fact]
    public async Task Play_sessions_add_to_playtime_and_last_played()
    {
        var game = (await _registrar.EnsureRecordAsync(Seed())).Game;
        var plays = new RecordPlayTracker(_fixture.Store);

        var session = await plays.StartAsync(game.Id, "pc");
        session.ShouldNotBeNull();
        await plays.EndAsync(session!.Value);

        (await plays.LastEndedAsync(game.Id)).ShouldNotBeNull();
        (await _catalog.GetAsync(game.Id))!.Play.SessionCount.ShouldBe(1);
    }
}
