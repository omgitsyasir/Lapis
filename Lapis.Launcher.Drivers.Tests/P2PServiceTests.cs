using System.Text.Json;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P;
using Lapis.Launcher.Drivers.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

/// <summary>Peers, pairing, shares and offers through the sidecar's v1.* methods.</summary>
public class P2PServiceTests
{
    private const string TreeHash = "tree:blake3:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task Peers_carry_role_badges_and_online_state()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.peers.list"] = _ => new object[]
        {
            new { deviceId = "AAA-1", name = "Deck", role = "full", state = "connected-lan" },
            new { deviceId = "BBB-2", remoteName = "Friend PC", role = "restricted", state = "disconnected" },
            new { deviceId = "CCC-3", name = "Server", role = "admin", state = "relayed" },
        };

        var peers = await h.Service.ListPeersAsync();

        peers.Select(p => (p.Name, p.Role, p.Online)).ShouldBe([("Deck", PeerRole.Full, true), ("Friend PC", PeerRole.Restricted, false), ("Server", PeerRole.Admin, true)]);
    }

    [Fact]
    public async Task A_pairing_link_is_an_invite_and_the_chosen_role_is_applied_when_pairing_succeeds()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.pair.start"] = p => new { sessionId = "S1", mode = p.GetProperty("mode").GetString(), uri = "lapis://pair?v=1&id=X", expiresAt = DateTime.UtcNow.AddMinutes(10) };
        h.Fake.Handlers["v1.peer.role"] = p => new { deviceId = p.GetProperty("peer").GetString(), role = p.GetProperty("role").GetString(), state = "connected-lan", name = "New" };

        var link = await h.Service.CreatePairingLinkAsync(PeerRole.Full);
        link.ShouldStartWith("lapis://pair");
        h.Fake.Calls.First(c => c.Method == "v1.pair.start").Params.GetProperty("mode").GetString().ShouldBe("invite");

        // New peers always join restricted: nothing is widened until pairing completes
        h.Fake.MethodsCalled.ShouldNotContain("v1.peer.role");

        await h.Fake.PushEventAsync("pair.succeeded", new { sessionId = "S1", deviceId = "NEW-PEER", mode = "invite", role = "host" });
        await P2PHarness.WaitAsync(() => h.Fake.MethodsCalled.Contains("v1.peer.role"));

        var call = h.Fake.Calls.First(c => c.Method == "v1.peer.role").Params;
        call.GetProperty("peer").GetString().ShouldBe("NEW-PEER");
        call.GetProperty("role").GetString().ShouldBe("full");
    }

    [Fact]
    public async Task A_restricted_invite_never_asks_for_a_role()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.pair.start"] = _ => new { sessionId = "S2", mode = "invite", uri = "lapis://pair?x", expiresAt = DateTime.UtcNow };

        await h.Service.CreatePairingLinkAsync(PeerRole.Restricted);
        await h.Fake.PushEventAsync("pair.succeeded", new { sessionId = "S2", deviceId = "F", mode = "invite", role = "host" });
        await Task.Delay(150);

        h.Fake.MethodsCalled.ShouldNotContain("v1.peer.role");
    }

    [Fact]
    public async Task Accepting_an_invite_returns_the_new_peer()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.pair.accept"] = p => new { deviceId = "HOST-1", name = "Desktop", role = "restricted", state = "connected-lan" };

        var peer = await h.Service.AcceptPairingAsync("lapis://pair?v=1&id=HOST-1");

        peer!.PeerId.ShouldBe("HOST-1");
        peer.Role.ShouldBe(PeerRole.Restricted);
    }

    [Fact]
    public async Task A_failed_pairing_is_null_not_an_exception()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.pair.accept"] = _ => throw new Lapis.Launcher.Drivers.P2P.Rpc.P2PRpcException(-32004, "pairing failed");

        (await h.Service.AcceptPairingAsync("lapis://pair?bad")).ShouldBeNull();
    }

    [Fact]
    public async Task Setting_a_role_goes_through_v1_peer_role()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.peer.role"] = _ => new { deviceId = "P", role = "admin", state = "disconnected" };

        (await h.Service.SetRoleAsync("P", PeerRole.Admin)).ShouldBeTrue();
        h.Fake.Calls.Last(c => c.Method == "v1.peer.role").Params.GetProperty("role").GetString().ShouldBe("admin");
    }

    [Fact]
    public async Task A_peer_dropped_by_its_introducer_raises_a_peers_changed()
    {
        await using var h = await P2PHarness.RunningAsync();
        var changed = 0;
        h.Service.PeersChanged += (_, _) => Interlocked.Increment(ref changed);

        await h.Fake.PushEventAsync("peer.unintroduced", new { deviceId = "X", introducer = "Y" });

        await P2PHarness.WaitAsync(() => changed > 0);
    }

    [Fact]
    public void Shares_are_named_by_the_tree_hash()
    {
        P2PNames.ShareFor(TreeHash).ShouldBe("t-0123456789abcdef0123456789abcdef01234567");
        P2PNames.ShareFor("sha1:abc").ShouldBeNull();
        P2PNames.IsShareOf("t-0123456789abcdef0123456789abcdef01234567", TreeHash).ShouldBeTrue();
        P2PNames.HashPrefixOf("t-0123456789abcdef0123456789abcdef01234567").ShouldNotBeNull();
        P2PNames.HashPrefixOf("pictures").ShouldBeNull();
    }

    private static (Dictionary<string, JsonElement> Config, Action<P2PHarness> Install) FakeConfig()
    {
        var store = new Dictionary<string, JsonElement>();

        void Install(P2PHarness h)
        {
            h.Fake.Handlers["v1.config.get"] = p => store.TryGetValue(p.GetProperty("path").GetString()!, out var v) ? v : (object?)null;
            h.Fake.Handlers["v1.config.set"] = p => { store[p.GetProperty("path").GetString()!] = p.GetProperty("value").Clone(); return new { ok = true }; };
        }

        return (store, Install);
    }

    [Fact]
    public async Task Sharing_a_game_adds_a_share_named_by_the_hash_visible_only_to_the_peers_named()
    {
        await using var h = await P2PHarness.RunningAsync();
        var (config, install) = FakeConfig();
        install(h);
        var folder = Path.Combine(h.Folder, "game");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.exe"), "x");

        var share = await h.Service.ShareGameAsync(new ShareGameRequest(CatalogKey.ForSteam(480), "Spacewar", TreeHash, folder, 1234, ["PEER-A"]));

        share!.ShareId.ShouldBe("t-0123456789abcdef0123456789abcdef01234567");
        var shares = config["shares"].EnumerateArray().ToList();
        shares.Count.ShouldBe(1);
        shares[0].GetProperty("path").GetString().ShouldBe(folder);
        shares[0].GetProperty("allow").EnumerateArray().Select(e => e.GetString()).ShouldBe(["PEER-A"]);
        shares[0].TryGetProperty("allowAllTrusted", out var all).ShouldBeTrue();
        all.GetBoolean().ShouldBeFalse();

        (await h.Service.ListSharesAsync("PEER-A")).Single().Title.ShouldBe("Spacewar");
        (await h.Service.ListSharesAsync("PEER-B")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_game_with_an_overlay_is_shared_as_its_base_without_the_overlay_files()
    {
        await using var h = await P2PHarness.RunningAsync();
        var (config, install) = FakeConfig();
        install(h);

        var folder = Path.Combine(h.Folder, "game");
        Directory.CreateDirectory(Path.Combine(folder, ".lapis-vanilla", "files"));
        File.WriteAllText(Path.Combine(folder, "game.exe"), "exe");
        File.WriteAllText(Path.Combine(folder, "steam_api64.dll"), "EMULATOR");
        File.WriteAllText(Path.Combine(folder, ".lapis-vanilla", "files", "steam_api64.dll"), "ORIGINAL");
        Directory.CreateDirectory(Path.Combine(folder, "steam_settings"));
        File.WriteAllText(Path.Combine(folder, "steam_settings", "configs.user.ini"), "[user]");

        var manifest = new Lapis.Launcher.Core.Overlays.OverlayManifest
        {
            Provider = "lapis-gbe",
            Files =
            [
                new("steam_api64.dll", true, 8, new string('a', 64), 8, new string('b', 64)),
                new("steam_settings/configs.user.ini", false, 6, new string('c', 64)),
            ],
        };
        File.WriteAllText(Path.Combine(folder, ".lapis-vanilla", "overlay-lapis-gbe.json"), JsonSerializer.Serialize(manifest));

        await h.Service.ShareGameAsync(new ShareGameRequest(CatalogKey.ForSteam(480), "Spacewar", TreeHash, folder, 100, ["P"]));

        var path = config["shares"][0].GetProperty("path").GetString()!;
        path.ShouldNotBe(folder);
        File.ReadAllText(Path.Combine(path, "steam_api64.dll")).ShouldBe("ORIGINAL");
        File.Exists(Path.Combine(path, "game.exe")).ShouldBeTrue();
        Directory.Exists(Path.Combine(path, "steam_settings")).ShouldBeFalse();
        Directory.Exists(Path.Combine(path, ".lapis-vanilla")).ShouldBeFalse();
    }

    [Fact]
    public async Task Sharing_needs_a_tree_hash_and_a_folder()
    {
        await using var h = await P2PHarness.RunningAsync();
        var (_, install) = FakeConfig();
        install(h);

        (await h.Service.ShareGameAsync(new ShareGameRequest(CatalogKey.ForSteam(1), "x", "not-a-hash", h.Folder, 1, []))).ShouldBeNull();
        (await h.Service.ShareGameAsync(new ShareGameRequest(CatalogKey.ForSteam(1), "x", TreeHash, Path.Combine(h.Folder, "missing"), 1, []))).ShouldBeNull();
    }

    [Fact]
    public async Task Unsharing_removes_the_share()
    {
        await using var h = await P2PHarness.RunningAsync();
        var (config, install) = FakeConfig();
        install(h);
        var share = await h.Service.ShareGameAsync(new ShareGameRequest(CatalogKey.ForSteam(480), "S", TreeHash, h.Folder, 1, ["P"]));

        (await h.Service.UnshareGameAsync(share!.ShareId)).ShouldBeTrue();

        config["shares"].GetArrayLength().ShouldBe(0);
        (await h.Service.ListSharesAsync()).ShouldBeEmpty();
        (await h.Service.UnshareGameAsync("nothing")).ShouldBeFalse();
    }

    private static object Offer(string id = "T1", long size = 1000, string state = "pending", string direction = "in")
        => new { id, direction, peer = "FRIEND", name = "Quake", state, bytesTotal = size, createdAt = DateTime.UtcNow };

    [Fact]
    public async Task Incoming_pending_transfers_are_offers_and_others_are_not()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { Offer("T1"), Offer("T2", state: "active"), Offer("T3", direction: "out", state: "offered") };

        var offers = await h.Service.ListOffersAsync();

        offers.Select(o => o.OfferId).ShouldBe(["T1"]);
        offers[0].FromPeerId.ShouldBe("FRIEND");
    }

    [Fact]
    public async Task Approving_needs_a_folder_with_room_and_then_approves_into_it()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { Offer("T1", 10_000_000) };
        h.Fake.Handlers["v1.transfer.approve"] = _ => Offer("T1", state: "active");
        var folder = Path.Combine(h.Folder, "in");

        (await h.Service.RespondToOfferAsync("T1", true, null)).Problem.ShouldContain("folder");
        (await h.Service.RespondToOfferAsync("T1", true, "relative")).Ok.ShouldBeFalse();

        h.Disk.Free = 1_000_000;
        var tooSmall = await h.Service.RespondToOfferAsync("T1", true, folder);
        tooSmall.Ok.ShouldBeFalse();
        tooSmall.Problem.ShouldContain("Not enough free space");
        h.Fake.MethodsCalled.ShouldNotContain("v1.transfer.approve");

        h.Disk.Free = 100_000_000;
        (await h.Service.RespondToOfferAsync("T1", true, folder)).Ok.ShouldBeTrue();

        var approve = h.Fake.Calls.Single(c => c.Method == "v1.transfer.approve").Params;
        approve.GetProperty("id").GetString().ShouldBe("T1");
        approve.GetProperty("directory").GetString().ShouldBe(folder);
    }

    [Fact]
    public async Task Rejecting_needs_no_folder_and_a_settled_offer_is_gone()
    {
        await using var h = await P2PHarness.RunningAsync();
        h.Fake.Handlers["v1.transfer.list"] = _ => new[] { Offer("T1") };
        h.Fake.Handlers["v1.transfer.reject"] = _ => Offer("T1", state: "rejected");

        (await h.Service.RespondToOfferAsync("T1", false, null)).Ok.ShouldBeTrue();
        h.Fake.MethodsCalled.ShouldContain("v1.transfer.reject");
        (await h.Service.RespondToOfferAsync("NOPE", false, null)).Problem.ShouldContain("no longer");
    }
}
