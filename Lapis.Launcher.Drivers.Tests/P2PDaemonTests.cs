using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P;
using Lapis.Launcher.Drivers.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

/// <summary>The sidecar's lifecycle over a fake JSON-RPC daemon: no binary, socket or network.</summary>
public class P2PDaemonTests
{
    [Fact]
    public async Task Starts_checks_capabilities_subscribes_and_reports_running()
    {
        await using var h = await P2PHarness.RunningAsync();

        h.Daemon.Status.ShouldBe(P2PStatus.Running);
        h.Daemon.DeviceId.ShouldBe("AAAAAAA-BBBBBBB");
        h.Daemon.Capabilities!.Has("transfer.multisource").ShouldBeTrue();
        h.Fake.MethodsCalled.ShouldContain("v1.capabilities");
        h.Fake.MethodsCalled.ShouldContain("v1.events.subscribe");
        h.Fake.Calls.First(c => c.Method == "v1.events.subscribe").Params.GetProperty("types").EnumerateArray().Select(e => e.GetString()).ShouldContain("transfer.*");
    }

    [Fact]
    public async Task Without_the_binary_it_is_unavailable_and_every_call_is_empty()
    {
        await using var h = new P2PHarness();
        h.Daemon = new P2PDaemon(h.Options(createBinary: false), h.Fake, h.Fake);
        h.Service = new P2PService(h.Daemon, h.Disk);

        await h.Daemon.StartAsync();

        h.Daemon.Status.ShouldBe(P2PStatus.Unavailable);
        h.Fake.Starts.ShouldBe(0);
        (await h.Service.ListPeersAsync()).ShouldBeEmpty();
        (await h.Service.CreatePairingLinkAsync(PeerRole.Full)).ShouldBeNull();
        (await h.Service.ListOffersAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_checksum_that_does_not_match_stops_it_from_starting()
    {
        await using var h = new P2PHarness();
        var options = h.Options(requireChecksum: true);
        File.WriteAllText(h.BinaryPath + ".sha256", new string('0', 64) + " *lapis-p2p\n");
        h.Daemon = new P2PDaemon(options, h.Fake, h.Fake);

        await h.Daemon.StartAsync();

        h.Daemon.Status.ShouldBe(P2PStatus.Failed);
        h.Daemon.StatusDetail.ShouldContain("SHA-256");
        h.Fake.Starts.ShouldBe(0);
    }

    [Fact]
    public async Task A_matching_checksum_is_accepted()
    {
        await using var h = new P2PHarness();
        var options = h.Options(requireChecksum: true);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(h.BinaryPath))).ToLowerInvariant();
        File.WriteAllText(h.BinaryPath + ".sha256", $"{hash} *{P2PBinary.FileName}\n");

        P2PBinary.Check(options).IsUsable.ShouldBeTrue();
    }

    [Fact]
    public void Reads_the_expected_hash_from_a_sha256sum_file()
    {
        var text = $"{new string('a', 64)} *other.exe\n{new string('b', 64)} *lapis-p2p.exe\n";

        P2PBinary.ExpectedHash(text, "lapis-p2p.exe").ShouldBe(new string('b', 64));
        P2PBinary.ExpectedHash("garbage", "lapis-p2p.exe").ShouldBeNull();
    }

    [Theory]
    [InlineData("0.2.0", "standard", "transfer", "version")]
    [InlineData("0.1.0", "core", "transfer", "core tier")]
    [InlineData("0.1.0", "standard", "pairing", "lacks")]
    public async Task An_incompatible_binary_is_reported_and_never_driven(string version, string tier, string feature, string reason)
    {
        await using var h = await P2PHarness.RunningAsync(f =>
        {
            f.Version = version;
            f.Tier = tier;
            f.Features = [feature];
        });

        h.Daemon.Status.ShouldBe(P2PStatus.Incompatible);
        h.Daemon.StatusDetail.ShouldContain(reason);
        h.Daemon.Client.ShouldBeNull();
        h.Fake.MethodsCalled.ShouldNotContain("v1.events.subscribe");
    }

    [Fact]
    public async Task A_crash_restarts_it_and_it_is_running_again()
    {
        await using var h = await P2PHarness.RunningAsync();

        h.Fake.Crash();
        await P2PHarness.WaitAsync(() => h.Fake.Starts == 2 && h.Daemon.Status == P2PStatus.Running);

        h.Fake.Starts.ShouldBe(2);
        h.Daemon.Client.ShouldNotBeNull();
    }

    [Fact]
    public async Task It_gives_up_after_the_restart_delays_run_out()
    {
        await using var h = new P2PHarness();
        h.Fake.EmitStarted = false;
        h.Daemon = new P2PDaemon(h.Options() with { StartTimeout = TimeSpan.FromMilliseconds(50) }, h.Fake, h.Fake);

        await h.Daemon.StartAsync();
        await P2PHarness.WaitAsync(() => h.Daemon.Status == P2PStatus.Failed);

        h.Fake.Starts.ShouldBe(3);
    }

    [Fact]
    public async Task Stop_asks_for_a_clean_shutdown()
    {
        await using var h = await P2PHarness.RunningAsync();

        await h.Daemon.StopAsync();

        h.Fake.MethodsCalled.ShouldContain("v1.daemon.shutdown");
        h.Daemon.Status.ShouldBe(P2PStatus.Unavailable);
    }

    [Fact]
    public async Task Events_reach_subscribers()
    {
        await using var h = await P2PHarness.RunningAsync();
        var seen = new List<string>();
        h.Daemon.EventReceived += e => { lock (seen) seen.Add(e.Type + ":" + e.String("deviceId")); };

        await h.Fake.PushEventAsync("peer.connected", new { deviceId = "PEER-1" });

        await P2PHarness.WaitAsync(() => { lock (seen) return seen.Count == 1; });
        seen[0].ShouldBe("peer.connected:PEER-1");
    }
}
