using System.Text.Json;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Drivers.P2P;
using Lapis.Launcher.Drivers.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

/// <summary>Multi-source swarm acquisition, co-op bridging and peer save sync over the fake sidecar.</summary>
public class P2PTransferTests
{
    private const string TreeHash = "tree:blake3:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Share = "t-0123456789abcdef0123456789abcdef01234567";

    private sealed class Progress : ITransferProgress
    {
        public List<TransferJob> Reports { get; } = [];
        public List<string> Lines { get; } = [];
        public void Report(TransferJob job) => Reports.Add(job);
        public void Log(string line) => Lines.Add(line);
    }

    private sealed class FixedHasher(string root) : ITreeHasher
    {
        public Task<TreeHashSummary> HashAsync(string folder, bool writeTreeFile, CancellationToken cancellationToken = default) => Task.FromResult(new TreeHashSummary(root, 1, 1));
    }

    private static TransferJob JobFor(P2PHarness h, string destination)
    {
        var request = P2PAcquisitionDriver.RequestFor(CatalogKey.ForSteam(480), "Spacewar", destination, "PEER-A", TreeHash, "Deck");
        return new TransferJob { Id = Guid.NewGuid(), Kind = TransferKind.Swarm, Status = TransferStatus.Running, CatalogKey = request.Key, Title = request.Title, DriverKey = request.DriverKey, Destination = destination, DriverState = request.DriverState, Attempt = 1 };
    }

    private static void Script(P2PHarness h, params object[] states)
    {
        var polls = 0;
        h.Fake.Handlers["v1.transfer.pull"] = p =>
        {
            // The sidecar writes the share into the directory it was given, in a folder named for the share
            var dir = Path.Combine(p.GetProperty("directory").GetString()!, Share);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "game.exe"), "exe");
            return new { id = "T9", direction = "in", peer = "PEER-A", name = Share, state = "requested" };
        };
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { states[Math.Min(polls++, states.Length - 1)] };
    }

    private static object Active(long done, long total, params object[] sources)
        => new { id = "T9", direction = "in", peer = "PEER-A", name = Share, state = "active", bytesDone = done, bytesTotal = total, sources };

    private static object Done(long total) => new { id = "T9", direction = "in", peer = "PEER-A", name = Share, state = "completed", bytesDone = total, bytesTotal = total };

    [Fact]
    public async Task The_request_is_a_swarm_job_for_the_share_named_by_the_hash()
    {
        var request = P2PAcquisitionDriver.RequestFor(CatalogKey.ForSteam(480), "Spacewar", "D:/Games/Spacewar", "PEER-A", TreeHash, "Deck", ["PEER-B"]);

        request.Kind.ShouldBe(TransferKind.Swarm);
        request.DriverKey.ShouldBe("p2p");
        request.Source!.Kind.ShouldBe(GameSourceKind.Peer);
        request.Source.ManifestHash.ShouldBe(TreeHash);

        var state = JsonSerializer.Deserialize<SwarmJobState>(request.DriverState!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        state.Share.ShouldBe(Share);
        state.ExtraSources.ShouldBe(["PEER-B"]);
        Should.Throw<ArgumentException>(() => P2PAcquisitionDriver.RequestFor(CatalogKey.ForSteam(1), "x", "d", "p", "nope"));
    }

    [Fact]
    public async Task Pulls_with_auto_sources_streams_progress_and_source_states_then_delivers_the_files()
    {
        await using var h = await P2PHarness.RunningAsync();
        Script(h,
            Active(0, 100),
            Active(40, 100, new { peer = "PEER-A", state = "active", bytes = 25L }, new { peer = "PEER-B", state = "active", bytes = 15L, auto = true }),
            Active(80, 100, new { peer = "PEER-A", state = "active", bytes = 40L }, new { peer = "PEER-B", state = "mismatch", bytes = 15L }),
            Done(100));
        var dest = Path.Combine(h.Folder, "Spacewar");
        var progress = new Progress();
        var driver = new P2PAcquisitionDriver(h.Daemon, new FixedHasher(TreeHash)) { PollInterval = TimeSpan.FromMilliseconds(5) };

        var result = await driver.AcquireAsync(JobFor(h, dest), progress, CancellationToken.None);

        result.Status.ShouldBe(TransferStatus.Completed);
        result.Progress.ShouldBe(1);
        File.ReadAllText(Path.Combine(dest, "game.exe")).ShouldBe("exe");
        Directory.Exists(dest + ".p2p-" + result.Id.ToString("N")[..8]).ShouldBeFalse();

        var pull = h.Fake.Calls.Single(c => c.Method == "v1.transfer.pull").Params;
        pull.GetProperty("peer").GetString().ShouldBe("PEER-A");
        pull.GetProperty("share").GetString().ShouldBe(Share);
        pull.GetProperty("autoSources").GetBoolean().ShouldBeTrue();

        progress.Reports.Select(r => r.Progress).Where(p => p != null).ShouldContain(0.4);
        progress.Reports.Last().DriverState!.ShouldContain("PEER-B");
        progress.Lines.ShouldContain(l => l.Contains("mismatch"));
        JsonSerializer.Deserialize<SwarmJobState>(result.DriverState!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.TransferId.ShouldBe("T9");
    }

    [Fact]
    public async Task Files_that_are_not_the_shared_build_fail_the_job()
    {
        await using var h = await P2PHarness.RunningAsync();
        Script(h, Done(100));
        var driver = new P2PAcquisitionDriver(h.Daemon, new FixedHasher("tree:blake3:" + new string('f', 64))) { PollInterval = TimeSpan.FromMilliseconds(5) };

        var result = await driver.AcquireAsync(JobFor(h, Path.Combine(h.Folder, "G")), new Progress(), CancellationToken.None);

        result.Status.ShouldBe(TransferStatus.Failed);
        result.Error!.Code.ShouldBe("swarm.hash");
        result.Error.Retryable.ShouldBeTrue();
    }

    [Fact]
    public async Task A_sidecar_failure_becomes_a_job_error_not_an_exception()
    {
        await using var h = await P2PHarness.RunningAsync();
        Script(h, new { id = "T9", direction = "in", peer = "PEER-A", name = Share, state = "failed", error = "peer went away" });
        var driver = new P2PAcquisitionDriver(h.Daemon) { PollInterval = TimeSpan.FromMilliseconds(5) };

        var result = await driver.AcquireAsync(JobFor(h, Path.Combine(h.Folder, "G")), new Progress(), CancellationToken.None);

        result.Status.ShouldBe(TransferStatus.Failed);
        result.Error!.Code.ShouldBe("swarm.failed");
        result.Error.Message.ShouldContain("peer went away");
    }

    [Fact]
    public async Task A_peer_that_has_not_shared_it_is_not_retryable_advice()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.transfer.pull"] = _ => throw new Lapis.Launcher.Drivers.P2P.Rpc.P2PRpcException(-32005, "forbidden");
        var driver = new P2PAcquisitionDriver(h.Daemon);

        var result = await driver.AcquireAsync(JobFor(h, Path.Combine(h.Folder, "G")), new Progress(), CancellationToken.None);

        result.Error!.Retryable.ShouldBeFalse();
        result.Error.Action.ShouldContain("shared");
    }

    [Fact]
    public async Task Cancelling_cancels_the_transfer_on_the_sidecar()
    {
        await using var h = await P2PHarness.RunningAsync();
        Script(h, Active(1, 100));
        h.Fake.Handlers["v1.transfer.cancel"] = _ => new { id = "T9", direction = "in", peer = "PEER-A", name = Share, state = "cancelled" };
        var driver = new P2PAcquisitionDriver(h.Daemon) { PollInterval = TimeSpan.FromMilliseconds(5) };
        using var cts = new CancellationTokenSource();
        var progress = new Progress();
        var run = driver.AcquireAsync(JobFor(h, Path.Combine(h.Folder, "G")), progress, cts.Token);

        await P2PHarness.WaitAsync(() => progress.Reports.Count > 0);
        cts.Cancel();
        var result = await run;

        result.Status.ShouldBe(TransferStatus.Cancelled);
        h.Fake.MethodsCalled.ShouldContain("v1.transfer.cancel");
    }

    [Fact]
    public async Task A_resume_attaches_to_the_transfer_the_sidecar_already_has()
    {
        await using var h = await P2PHarness.RunningAsync();
        Script(h, Done(10));
        var job = JobFor(h, Path.Combine(h.Folder, "G"));
        var state = JsonSerializer.Deserialize<SwarmJobState>(job.DriverState!, new JsonSerializerOptions(JsonSerializerDefaults.Web))! with { TransferId = "T9" };
        job = job with { DriverState = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { Active(5, 10) };
        var driver = new P2PAcquisitionDriver(h.Daemon) { PollInterval = TimeSpan.FromMilliseconds(5) };
        using var cts = new CancellationTokenSource(200);

        await driver.AcquireAsync(job, new Progress(), cts.Token);

        h.Fake.MethodsCalled.ShouldNotContain("v1.transfer.pull");
    }

    [Fact]
    public async Task Without_the_sidecar_it_fails_soft()
    {
        await using var h = new P2PHarness();
        h.Daemon = new P2PDaemon(h.Options(createBinary: false), h.Fake, h.Fake);
        var driver = new P2PAcquisitionDriver(h.Daemon);

        var result = await driver.AcquireAsync(JobFor(h, "x"), new Progress(), CancellationToken.None);

        result.Error!.Code.ShouldBe("p2p.unavailable");
        (await driver.CanAcquireAsync(new GameEntity { CatalogKey = CatalogKey.ForSteam(480) })).ShouldBeFalse();
    }

    [Fact]
    public async Task It_can_acquire_only_games_a_peer_source_names_by_hash()
    {
        await using var h = await P2PHarness.RunningAsync();
        var driver = new P2PAcquisitionDriver(h.Daemon);
        var peerSource = new GameSource(GameSourceKind.Peer, "p2p", "PEER-A", Share, "Deck", TreeHash);

        (await driver.CanAcquireAsync(new GameEntity { Sources = [peerSource] })).ShouldBeTrue();
        (await driver.CanAcquireAsync(new GameEntity { Sources = [peerSource with { ManifestHash = null }] })).ShouldBeFalse();
        (await driver.CanAcquireAsync(new GameEntity())).ShouldBeFalse();
    }

    // ----- Co-op -----

    [Fact]
    public async Task Hosting_exposes_each_udp_port_as_a_datagram_service_to_the_chosen_peers_and_bridges_discovery()
    {
        await using var h = await P2PHarness.RunningAsync();
        var bridges = new Dictionary<string, JsonElement>();
        h.Fake.Handlers["v1.services.expose"] = _ => new { };
        h.Fake.Handlers["v1.config.get"] = p => bridges.TryGetValue(p.GetProperty("path").GetString()!, out var v) ? v : (object?)null;
        h.Fake.Handlers["v1.config.set"] = p => { bridges[p.GetProperty("path").GetString()!] = p.GetProperty("value").Clone(); return new { ok = true }; };
        var coop = new P2PCoopBridge(h.Daemon, h.Service);

        var session = await coop.HostAsync("steam:480", [27015, 27016], ["PEER-A"]);

        session!.IsHost.ShouldBeTrue();
        var exposes = h.Fake.Calls.Where(c => c.Method == "v1.services.expose").Select(c => c.Params).ToList();
        exposes.Count.ShouldBe(2);
        exposes[0].GetProperty("target").GetString().ShouldBe("127.0.0.1:27015");
        exposes[0].GetProperty("mode").GetString().ShouldBe("datagram");
        exposes[0].GetProperty("protocols").EnumerateArray().Select(e => e.GetString()).ShouldBe(["udp"]);
        exposes[0].GetProperty("allow").EnumerateArray().Select(e => e.GetString()).ShouldBe(["PEER-A"]);
        bridges["bridges"].EnumerateArray().Single().GetProperty("port").GetInt32().ShouldBe(27015);
        coop.Sessions.Count.ShouldBe(1);

        (await coop.EndAsync(session.SessionId)).ShouldBeTrue();
        h.Fake.MethodsCalled.Count(m => m == "v1.services.unexpose").ShouldBe(2);
        bridges["bridges"].GetArrayLength().ShouldBe(0);
        coop.Sessions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Joining_binds_the_same_loopback_ports_for_the_hosts_services()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.services.connect"] = p => new { id = p.GetProperty("listen").GetString(), peer = "HOST", service = p.GetProperty("service").GetString(), listen = p.GetProperty("listen").GetString() };
        h.Fake.Handlers["v1.config.get"] = _ => null;
        h.Fake.Handlers["v1.config.set"] = _ => new { ok = true };
        var coop = new P2PCoopBridge(h.Daemon, h.Service);

        var session = await coop.JoinAsync("steam:480", "HOST", [27015]);

        session!.IsHost.ShouldBeFalse();
        var connect = h.Fake.Calls.Single(c => c.Method == "v1.services.connect").Params;
        connect.GetProperty("peer").GetString().ShouldBe("HOST");
        connect.GetProperty("listen").GetString().ShouldBe("127.0.0.1:27015");
        connect.GetProperty("mode").GetString().ShouldBe("datagram");

        await coop.EndAsync(session.SessionId);
        h.Fake.MethodsCalled.ShouldContain("v1.services.disconnect");
    }

    [Theory]
    [InlineData(new int[0], false)]
    [InlineData(new[] { 0 }, false)]
    [InlineData(new[] { 70000 }, false)]
    [InlineData(new[] { 1, 1 }, false)]
    [InlineData(new[] { 27015 }, true)]
    public void Co_op_ports_are_validated(int[] ports, bool valid) => P2PCoopBridge.ValidPorts(ports).ShouldBe(valid);

    [Fact]
    public async Task A_host_with_nobody_to_host_for_does_nothing()
    {
        await using var h = await P2PHarness.RunningAsync();
        var coop = new P2PCoopBridge(h.Daemon, h.Service);

        (await coop.HostAsync("steam:480", [27015], [])).ShouldBeNull();
        h.Fake.MethodsCalled.ShouldNotContain("v1.services.expose");
    }

    // ----- Save sync -----

    private static SaveSyncTarget Target() => new(Guid.NewGuid(), "steam:480", "Spacewar", Guid.NewGuid(), "C:/g", "", [], null, false);

    private static async Task<(P2PHarness H, P2PSaveSyncProvider Provider, string Root)> SavesAsync(string device, bool trusted = true)
    {
        var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.peers.list"] = _ => trusted ? new object[] { new { deviceId = "OWN-DEVICE", name = "Deck", role = "full", state = "connected-lan" } } : [];
        h.Fake.Handlers["v1.config.get"] = _ => null;
        h.Fake.Handlers["v1.config.set"] = _ => new { ok = true };
        var root = Path.Combine(h.Folder, "saves");
        var provider = new P2PSaveSyncProvider(h.Daemon, h.Service, new P2PSaveSyncOptions { Root = root, DeviceId = device, KeepCopies = 2, PullTimeout = TimeSpan.FromSeconds(2), PollInterval = TimeSpan.FromMilliseconds(5) });
        await provider.RefreshAsync();
        return (h, provider, root);
    }

    private static string Archive(string folder, string content = "save")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Save_sync_is_available_only_with_one_of_your_own_devices()
    {
        var (h, provider, _) = await SavesAsync("DEV1", trusted: false);
        await using var _h = h;

        provider.IsAvailable(Target()).ShouldBeFalse();
    }

    [Fact]
    public async Task Uploads_chain_each_snapshot_to_its_parent_and_share_only_with_own_devices()
    {
        var (h, provider, root) = await SavesAsync("DEV1");
        await using var _h = h;
        var target = Target();
        var archive = Archive(h.Folder);

        var first = await provider.UploadAsync(target, archive, new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        var second = await provider.UploadAsync(target, archive, new DateTime(2026, 1, 1, 11, 0, 0, DateTimeKind.Utc), CancellationToken.None);

        var node = SaveLineageGraph.ParseFileName(Directory.GetFiles(Path.Combine(root, "outbox", target.FolderName)).Single(f => f.Contains(second!.Id)))!;
        node.ParentId.ShouldBe(first!.Id);
        first.Id.ShouldBe("20260101T100000000Z-DEV1");

        var share = h.Fake.Calls.Last(c => c.Method == "v1.config.set" && c.Params.GetProperty("path").GetString() == "shares").Params.GetProperty("value").EnumerateArray().Last();
        share.GetProperty("allow").EnumerateArray().Select(e => e.GetString()).ShouldBe(["OWN-DEVICE"]);
        share.GetProperty("name").GetString().ShouldStartWith("sv-");
    }

    [Fact]
    public async Task Only_the_newest_copies_of_this_devices_own_snapshots_are_kept()
    {
        var (h, provider, root) = await SavesAsync("DEV1");
        await using var _h = h;
        var target = Target();
        var archive = Archive(h.Folder);

        for (var i = 0; i < 4; i++)
            await provider.UploadAsync(target, archive, new DateTime(2026, 1, 1, 10 + i, 0, 0, DateTimeKind.Utc), CancellationToken.None);

        Directory.GetFiles(Path.Combine(root, "outbox", target.FolderName), "*.zip").Length.ShouldBe(2);
    }

    [Fact]
    public async Task The_latest_is_pulled_from_own_devices_and_downloading_adopts_it_as_the_new_parent()
    {
        var (h, provider, root) = await SavesAsync("DEV1");
        await using var _h = h;
        var target = Target();
        var share = P2PNames.SaveShare(target.CanonicalId);

        // The other device made a save from nothing; its folder arrives through the pull
        h.Fake.Handlers["v1.transfer.pull"] = p =>
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(p.GetProperty("directory").GetString()!, share)).FullName, SaveLineageGraph.FileName(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), "DEV2", null)), "remote save");
            return new { id = "P1", direction = "in", peer = "OWN-DEVICE", name = share, state = "requested" };
        };
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { new { id = "P1", direction = "in", peer = "OWN-DEVICE", name = share, state = "completed" } };

        var latest = await provider.GetLatestAsync(target, CancellationToken.None);

        latest!.DeviceId.ShouldBe("DEV2");
        var destination = Path.Combine(h.Folder, "restored.zip");
        (await provider.DownloadAsync(target, latest, destination, CancellationToken.None)).ShouldBeTrue();
        File.ReadAllText(destination).ShouldBe("remote save");

        // The next save made here descends from the one just taken
        var mine = await provider.UploadAsync(target, Archive(h.Folder), new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        SaveLineageGraph.ParseFileName(Directory.GetFiles(Path.Combine(root, "outbox", target.FolderName)).Single(f => f.Contains(mine!.Id)))!.ParentId.ShouldBe(latest.Id);
    }

    [Fact]
    public async Task Two_devices_saving_from_the_same_parent_are_kept_and_never_overwritten()
    {
        var (h, provider, root) = await SavesAsync("DEV1");
        await using var _h = h;
        var target = Target();
        var share = P2PNames.SaveShare(target.CanonicalId);
        var outbox = Path.Combine(root, "outbox", target.FolderName);

        // This device saved first, then the other saved from the same (empty) parent
        await provider.UploadAsync(target, Archive(h.Folder, "mine"), new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc), CancellationToken.None);
        File.Delete(Path.Combine(root, "heads", target.FolderName + ".txt"));

        h.Fake.Handlers["v1.transfer.pull"] = p =>
        {
            var dir = Directory.CreateDirectory(Path.Combine(p.GetProperty("directory").GetString()!, share)).FullName;
            File.WriteAllText(Path.Combine(dir, SaveLineageGraph.FileName(new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc), "DEV2", null)), "theirs");
            return new { id = "P1", direction = "in", peer = "OWN-DEVICE", name = share, state = "requested" };
        };
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { new { id = "P1", direction = "in", peer = "OWN-DEVICE", name = share, state = "completed" } };

        var latest = await provider.GetLatestAsync(target, CancellationToken.None);

        latest!.DeviceId.ShouldBe("DEV2");
        var conflicts = Directory.GetFiles(Path.Combine(root, "conflicts", target.FolderName));
        conflicts.Length.ShouldBe(1);
        File.ReadAllText(conflicts[0]).ShouldBe("mine");
        Directory.GetFiles(outbox).Length.ShouldBe(1);
    }

    [Fact]
    public void Lineage_relations_are_ahead_behind_same_or_diverged()
    {
        var a = new LineageNode("A", null, "d1", DateTime.UtcNow);
        var b = new LineageNode("B", "A", "d2", DateTime.UtcNow);
        var c = new LineageNode("C", "A", "d1", DateTime.UtcNow);
        var graph = new SaveLineageGraph([a, b, c]);

        graph.Relate(null, "A").ShouldBe(SnapshotRelation.NoLocal);
        graph.Relate("A", "A").ShouldBe(SnapshotRelation.Same);
        graph.Relate("A", "B").ShouldBe(SnapshotRelation.Ahead);
        graph.Relate("B", "A").ShouldBe(SnapshotRelation.Behind);
        graph.Relate("B", "C").ShouldBe(SnapshotRelation.Diverged);
        graph.Heads().Select(n => n.Id).ShouldBe(["B", "C"], ignoreOrder: true);
    }

    [Fact]
    public void Snapshot_file_names_round_trip()
    {
        var name = SaveLineageGraph.FileName(new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc), "LB7-ITFU", "20260101T000000000Z-DEV9");
        var node = SaveLineageGraph.ParseFileName(name)!;

        node.Id.ShouldBe("20260102T030405678Z-LB7ITFU");
        node.ParentId.ShouldBe("20260101T000000000Z-DEV9");
        node.SavedOn.ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc));
        SaveLineageGraph.ParseFileName("notes.zip").ShouldBeNull();
    }
}
