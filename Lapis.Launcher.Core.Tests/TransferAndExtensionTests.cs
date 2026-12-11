using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.Presence;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public class TransferJobTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(TransferStatus.Queued, TransferStatus.Interrupted)]
    [InlineData(TransferStatus.Running, TransferStatus.Interrupted)]
    [InlineData(TransferStatus.Paused, TransferStatus.Interrupted)]
    [InlineData(TransferStatus.Completed, TransferStatus.Completed)]
    [InlineData(TransferStatus.Failed, TransferStatus.Failed)]
    [InlineData(TransferStatus.Cancelled, TransferStatus.Cancelled)]
    public void Active_jobs_come_back_interrupted_after_a_restart(TransferStatus before, TransferStatus after)
    {
        var job = new TransferJob { Id = Guid.NewGuid(), Status = before, CreatedOn = Now.AddHours(-1) };

        var restored = job.AfterRestart(Now);

        restored.Status.ShouldBe(after);
        restored.IsActive.ShouldBeFalse();

        if (before != after)
            restored.EndedOn.ShouldBe(Now);
    }

    [Fact]
    public void The_estimate_needs_a_total_and_a_speed()
    {
        new TransferJob { BytesDone = 25, BytesTotal = 125, BytesPerSecond = 10 }.EstimatedRemaining.ShouldBe(TimeSpan.FromSeconds(10));
        new TransferJob { BytesDone = 25, BytesTotal = null, BytesPerSecond = 10 }.EstimatedRemaining.ShouldBeNull();
        new TransferJob { BytesDone = 25, BytesTotal = 125, BytesPerSecond = 0 }.EstimatedRemaining.ShouldBeNull();
        new TransferJob { BytesDone = 125, BytesTotal = 125, BytesPerSecond = 10 }.EstimatedRemaining.ShouldBeNull();
    }
}

public class ExtensionTrustTests
{
    private static readonly IReadOnlySet<string> Trusted = new HashSet<string> { "pub-key" };

    private static ExtensionManifest Manifest(ExtensionKind kind, string file, string? publisher = null, string? signature = null, params string[] entryPoints)
        => new("lapis.gbe", "1.2.0", kind, "Lapis GBE", [new ExtensionFile(file, 3, "abc")], entryPoints, [], publisher, signature);

    private static Dictionary<string, string> Hashes(string file, string hash = "ABC") => new() { [file] = hash };

    [Fact]
    public void Data_only_packages_need_only_matching_hashes()
    {
        var preset = Manifest(ExtensionKind.Preset, "presets/saves.json");
        preset.IsExecutable.ShouldBeFalse();

        ExtensionTrust.Evaluate(preset, Hashes("presets/saves.json"), Trusted, false, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Allow);
        ExtensionTrust.Evaluate(preset, Hashes("presets/saves.json", "bad"), Trusted, false, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Refuse);
        ExtensionTrust.Evaluate(preset, new Dictionary<string, string>(), Trusted, false, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Refuse);

        var extra = Hashes("presets/saves.json");
        extra["sneaky.dll"] = "x";
        ExtensionTrust.Evaluate(preset, extra, Trusted, false, new HashSet<string>()).Reason.ShouldContain("sneaky.dll");
    }

    [Fact]
    public void Executables_need_a_trusted_valid_signature_and_approval_of_that_version()
    {
        var overlay = Manifest(ExtensionKind.Overlay, "steam_api64.dll", "pub-key", "sig");
        overlay.IsExecutable.ShouldBeTrue();
        var hashes = Hashes("steam_api64.dll");

        ExtensionTrust.Evaluate(Manifest(ExtensionKind.Overlay, "steam_api64.dll"), hashes, Trusted, true, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Refuse);
        ExtensionTrust.Evaluate(Manifest(ExtensionKind.Overlay, "steam_api64.dll", "other", "sig"), hashes, Trusted, true, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Refuse);
        ExtensionTrust.Evaluate(overlay, hashes, Trusted, signatureValid: false, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.Refuse);
        ExtensionTrust.Evaluate(overlay, hashes, Trusted, true, new HashSet<string>()).Decision.ShouldBe(ExtensionTrustDecision.NeedsApproval);
        ExtensionTrust.Evaluate(overlay, hashes, Trusted, true, new HashSet<string> { "lapis.gbe@1.2.0" }).Decision.ShouldBe(ExtensionTrustDecision.Allow);
        ExtensionTrust.Evaluate(overlay, hashes, Trusted, true, new HashSet<string> { "lapis.gbe@1.1.0" }).Decision.ShouldBe(ExtensionTrustDecision.NeedsApproval);
    }

    [Fact]
    public void A_script_or_an_entry_point_makes_a_package_executable()
    {
        Manifest(ExtensionKind.Preset, "run.ps1").IsExecutable.ShouldBeTrue();
        Manifest(ExtensionKind.Discover, "source.json", entryPoints: "source.json").IsExecutable.ShouldBeTrue();
        Manifest(ExtensionKind.Discover, "source.json").IsExecutable.ShouldBeFalse();
    }
}

public class PresenceTests
{
    [Fact]
    public void Privacy_trims_what_a_sink_may_show()
    {
        var state = new PresenceState(Guid.NewGuid(), "Quake III Arena", DateTime.UtcNow, "Deathmatch", "q3dm17", 3, 8);

        state.For(PresencePrivacy.Off).ShouldBeNull();
        state.For(PresencePrivacy.GameNameOnly)!.ShouldSatisfyAllConditions(
            s => s.Title.ShouldBe("Quake III Arena"),
            s => s.Details.ShouldBeNull(),
            s => s.PartySize.ShouldBeNull());
        state.For(PresencePrivacy.FullDetailsWithCoop).ShouldBe(state);
    }
}
