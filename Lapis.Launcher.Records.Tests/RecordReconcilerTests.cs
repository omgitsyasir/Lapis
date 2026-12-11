using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Lapis.Launcher.Records.Tests;

/// <summary>The rules every library provider shares (<see cref="RecordReconciler"/>), as a non-server provider uses them.</summary>
public class RecordReconcilerTests : IAsyncLifetime
{
    private const string Device = "device-1";

    private readonly RecordsFixture _fixture = new();

    public Task InitializeAsync() => _fixture.Store.MigrateAsync();

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    private static BindingKey Local(string folder) => new(SourceProviders.Local, Device, folder);

    /// <summary>What a provider does for one game: resolve, apply, save.</summary>
    private async Task<(RecordOutcome Outcome, Guid RecordId)> ReconcileAsync(
        BindingKey key, string title, GameIdentity? identity = null, string? installedAt = null, string? removeIfAt = null,
        IReadOnlyCollection<GameSavePath>? savePaths = null)
    {
        await using var context = await _fixture.Contexts.CreateDbContextAsync();

        var now = DateTime.UtcNow;
        var resolved = await RecordReconciler.ResolveAsync(context, key, title, null, identity, now);

        RecordReconciler.TouchBinding(resolved.Binding, title, now);
        RecordReconciler.ApplyBaseLayer(context, resolved.Record, installedAt, null, removeIfAt, now);

        if (savePaths != null)
            RecordReconciler.ReplaceSource(context, resolved.Record.SavePaths, savePaths, PathSources.LapisPacker);

        return (await RecordReconciler.SaveAsync(context, resolved, now), resolved.Record.Id);
    }

    [Fact]
    public async Task A_new_game_without_a_store_identity_gets_a_free_local_id()
    {
        var first = await ReconcileAsync(Local("c:/games/doom"), "DOOM");
        var second = await ReconcileAsync(Local("d:/games/doom"), "Doom");

        first.Outcome.ShouldBe(RecordOutcome.Created);
        second.Outcome.ShouldBe(RecordOutcome.Created);
        (await _fixture.Store.GetAsync(first.RecordId))!.CanonicalId.ShouldBe("local:doom");
        (await _fixture.Store.GetAsync(second.RecordId))!.CanonicalId.ShouldBe("local:doom-2");
    }

    [Fact]
    public async Task Reconciling_again_finds_the_game_by_its_binding_and_changes_nothing()
    {
        var first = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", GameIdentity.ForSteam("70"), installedAt: "c:/games/hl");
        var again = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", GameIdentity.ForSteam("70"), installedAt: "c:/games/hl");

        again.ShouldBe((RecordOutcome.Unchanged, first.RecordId));
        (await _fixture.Store.ListAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_store_identity_from_another_source_links_to_its_record()
    {
        var server = await ReconcileAsync(new BindingKey(SourceProviders.LapisServer, "http://server.lan", Guid.NewGuid().ToString("D")), "Half-Life", GameIdentity.ForSteam("70"));
        var local = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", GameIdentity.ForSteam("70"), installedAt: "c:/games/hl");

        local.ShouldBe((RecordOutcome.Linked, server.RecordId));

        var record = (await _fixture.Store.GetAsync(server.RecordId))!;
        record.SourceBindings.Select(b => b.Provider).OrderBy(p => p).ShouldBe([SourceProviders.LapisServer, SourceProviders.Local]);
        record.BaseLayer!.RootPath.ShouldBe("c:/games/hl");
    }

    [Fact]
    public async Task Two_copies_of_one_store_game_from_the_same_source_stay_apart()
    {
        var first = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", GameIdentity.ForSteam("70"));
        var second = await ReconcileAsync(Local("d:/backup/hl"), "Half-Life", GameIdentity.ForSteam("70"));

        second.Outcome.ShouldBe(RecordOutcome.Created);
        second.RecordId.ShouldNotBe(first.RecordId);
        (await _fixture.Store.GetAsync(second.RecordId))!.CanonicalId.ShouldBe("local:half-life");
    }

    [Fact]
    public async Task A_local_record_moves_to_its_store_identity_keeping_an_alias()
    {
        var before = await ReconcileAsync(Local("c:/games/hl"), "Half-Life");
        var after = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", GameIdentity.ForSteam("70"));

        after.ShouldBe((RecordOutcome.Updated, before.RecordId));

        var record = (await _fixture.Store.FindByCanonicalIdAsync("local:half-life"))!;
        record.Id.ShouldBe(before.RecordId);
        record.CanonicalId.ShouldBe("steam:70");
        record.Aliases.Select(a => a.CanonicalId).ShouldBe(["local:half-life"]);
    }

    [Fact]
    public async Task A_base_layer_is_removed_only_from_the_folder_its_source_put_there()
    {
        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", installedAt: "c:/games/hl");

        // Another source's folder: kept
        (await ReconcileAsync(Local("c:/games/hl"), "Half-Life", removeIfAt: "c:/elsewhere")).Outcome.ShouldBe(RecordOutcome.Unchanged);
        (await _fixture.Store.GetAsync(game.RecordId))!.BaseLayer.ShouldNotBeNull();

        (await ReconcileAsync(Local("c:/games/hl"), "Half-Life", removeIfAt: "c:/games/hl")).Outcome.ShouldBe(RecordOutcome.Updated);
        (await _fixture.Store.GetAsync(game.RecordId))!.BaseLayer.ShouldBeNull();
    }

    [Fact]
    public async Task A_sources_paths_are_replaced_as_a_set()
    {
        static GameSavePath Save(string path) => new() { Path = path, Type = GamePathType.File };

        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life", savePaths: [Save("{InstallDir}/SAVE"), Save("%AppData%/hl")]);
        await ReconcileAsync(Local("c:/games/hl"), "Half-Life", savePaths: [Save("%AppData%/hl")]);

        var record = (await _fixture.Store.GetAsync(game.RecordId))!;
        record.SavePaths.Select(p => (p.Path, p.Source)).ShouldBe([("%AppData%/hl", PathSources.LapisPacker)]);
    }

    [Fact]
    public void Sync_results_add_up()
    {
        var total = LibrarySyncResult.Empty
                    + LibrarySyncResult.For(RecordOutcome.Created)
                    + LibrarySyncResult.For(RecordOutcome.Linked)
                    + LibrarySyncResult.For(RecordOutcome.Unchanged)
                    + LibrarySyncResult.OneFailed;

        total.ShouldBe(new LibrarySyncResult(Seen: 4, Created: 1, Linked: 1, Updated: 0, Unchanged: 1, Failed: 1));
    }

    [Fact]
    public async Task Local_play_sessions_add_to_the_records_progression_once()
    {
        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life");
        var start = new DateTime(2026, 4, 1, 18, 0, 0, DateTimeKind.Utc);

        var session = (await _fixture.Store.StartLocalPlaySessionAsync(game.RecordId, Device, start))!.Value;

        (await _fixture.Store.EndLocalPlaySessionAsync(session, start.AddMinutes(45))).ShouldBeTrue();
        (await _fixture.Store.EndLocalPlaySessionAsync(session, start.AddHours(5))).ShouldBeFalse();

        var record = (await _fixture.Store.GetAsync(game.RecordId))!;
        record.ProgressionState.ShouldBe(new ProgressionState
        {
            FirstPlayedOn = start,
            LastPlayedOn = start.AddMinutes(45),
            PlaytimeSeconds = 45 * 60,
            SessionCount = 1,
        });

        var listed = (await _fixture.Store.ListLocalPlaySessionsAsync(game.RecordId)).Single();
        listed.DeviceId.ShouldBe(Device);
        listed.EndedOn.ShouldBe(start.AddMinutes(45));
    }

    [Fact]
    public async Task A_session_ending_before_it_started_counts_as_no_time()
    {
        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life");
        var start = new DateTime(2026, 4, 1, 18, 0, 0, DateTimeKind.Utc);
        var session = (await _fixture.Store.StartLocalPlaySessionAsync(game.RecordId, null, start))!.Value;

        await _fixture.Store.EndLocalPlaySessionAsync(session, start.AddMinutes(-5));

        var record = (await _fixture.Store.GetAsync(game.RecordId))!;
        record.ProgressionState!.PlaytimeSeconds.ShouldBe(0);
        record.ProgressionState.LastPlayedOn.ShouldBe(start);
    }

    [Fact]
    public async Task A_session_needs_a_record()
    {
        (await _fixture.Store.StartLocalPlaySessionAsync(Guid.NewGuid(), Device)).ShouldBeNull();
        (await _fixture.Store.EndLocalPlaySessionAsync(Guid.NewGuid())).ShouldBeFalse();
    }

    [Fact]
    public async Task Deleting_a_record_deletes_its_local_sessions()
    {
        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life");
        await _fixture.Store.StartLocalPlaySessionAsync(game.RecordId, Device);

        await using (var context = await _fixture.Contexts.CreateDbContextAsync())
        {
            context.GameRecords.Remove(await context.GameRecords.SingleAsync());
            await context.SaveChangesAsync();
        }

        await using var check = await _fixture.Contexts.CreateDbContextAsync();
        (await check.LocalPlaySessions.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_save_sync_policy_round_trips_and_clears()
    {
        var game = await ReconcileAsync(Local("c:/games/hl"), "Half-Life");
        var policy = new SaveSyncPolicy { Providers = ["local-folder", "lapis-server"] };

        (await _fixture.Store.SetSaveSyncPolicyAsync(game.RecordId, policy)).ShouldBeTrue();
        (await _fixture.Store.GetAsync(game.RecordId))!.SaveSyncPolicy.ShouldBe(policy);

        (await _fixture.Store.SetSaveSyncPolicyAsync(game.RecordId, null)).ShouldBeTrue();
        (await _fixture.Store.GetAsync(game.RecordId))!.SaveSyncPolicy.ShouldBeNull();

        (await _fixture.Store.SetSaveSyncPolicyAsync(Guid.NewGuid(), policy)).ShouldBeFalse();
    }
}
