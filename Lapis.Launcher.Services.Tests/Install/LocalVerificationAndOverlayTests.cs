using Xunit;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Drivers.Gbe;
using Lapis.Launcher.Services.Custom.TreeHash;
using Lapis.Launcher.Services.Install;
using Shouldly;

namespace Lapis.Launcher.Services.Tests.Install;

/// <summary>Offline verification and the Lapis GBE overlay on real BLAKE3 tree hashes.</summary>
public sealed class LocalVerificationAndOverlayTests : IDisposable
{
    private static readonly byte[] Pe = [.. "MZ"u8.ToArray(), .. new byte[600]];
    private static readonly byte[] OriginalApi = [.. "MZ"u8.ToArray(), .. "original-steam-api"u8.ToArray()];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "lapis-verify-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly TreeHashService _trees = new();
    private readonly Blake3TreeHasher _hasher;
    private readonly LocalTreeVerifier _verifier;
    private readonly string _gbe;

    public LocalVerificationAndOverlayTests()
    {
        _hasher = new Blake3TreeHasher(_trees);
        _verifier = new LocalTreeVerifier(_trees);

        Directory.CreateDirectory(_root);

        // Lapis GBE's own files
        _gbe = Path.Combine(_root, "_gbe");
        Directory.CreateDirectory(_gbe);
        File.WriteAllBytes(Path.Combine(_gbe, "steam_api64.dll"), [.. "MZ"u8.ToArray(), .. "gbe-64"u8.ToArray()]);
        File.WriteAllBytes(Path.Combine(_gbe, "steam_api.dll"), [.. "MZ"u8.ToArray(), .. "gbe-32"u8.ToArray()]);
        File.WriteAllText(Path.Combine(_gbe, "VERSION.txt"), "1.2.3");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private string NewGame(string name, bool steamApi = true, params string[] extra)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "game.exe"), Pe);
        File.WriteAllBytes(Path.Combine(folder, "data.pak"), [1, 2, 3, 4]);

        if (steamApi)
            File.WriteAllBytes(Path.Combine(folder, "steam_api64.dll"), OriginalApi);

        foreach (var file in extra)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            File.WriteAllBytes(Path.Combine(folder, file), Pe);
        }

        return folder;
    }

    private static GameEntity GameAt(string folder, string? treeHash, ProtectionInfo? protection = null) => new()
    {
        Id = Guid.NewGuid(),
        CatalogKey = CatalogKey.ForSteam(480),
        Title = "Spacewar",
        State = GameState.Installed,
        HasRecord = true,
        Install = new InstallInfo(folder, TreeHash: treeHash),
        Metadata = protection == null ? GameMetadata.Empty : GameMetadata.Empty with { Protection = protection },
    };

    private LapisGbeOverlayProvider Provider() => new(new FolderGbeBinarySource(() => _gbe), _hasher);

    private async Task<string> HashAsync(string folder) => (await _hasher.HashAsync(folder, writeTreeFile: true)).Root;

    [Fact]
    public async Task The_hasher_returns_the_tree_root_and_writes_the_tree_file()
    {
        var folder = NewGame("a");

        var summary = await _hasher.HashAsync(folder, writeTreeFile: true);

        summary.Root.ShouldStartWith("tree:blake3:");
        File.Exists(Path.Combine(folder, "lapis_tree.json")).ShouldBeTrue();
        (await _trees.ReadAsync(folder))!.Root.ShouldBe(summary.Root);
    }

    [Fact]
    public async Task A_folder_that_still_matches_its_hash_verifies()
    {
        var folder = NewGame("a");
        var game = GameAt(folder, await HashAsync(folder));

        var result = await _verifier.VerifyAsync(game);

        result.Status.ShouldBe(VerificationStatus.Verified);
        result.IsOk.ShouldBeTrue();
    }

    [Fact]
    public async Task A_changed_added_or_removed_file_is_a_mismatch_and_is_named()
    {
        var folder = NewGame("a", extra: "bin/tool.exe");
        var game = GameAt(folder, await HashAsync(folder));

        File.WriteAllBytes(Path.Combine(folder, "data.pak"), [9, 9, 9]);
        File.WriteAllBytes(Path.Combine(folder, "new.dll"), Pe);
        File.Delete(Path.Combine(folder, "bin", "tool.exe"));

        var result = await _verifier.VerifyAsync(game);

        result.Status.ShouldBe(VerificationStatus.Mismatch);
        result.Changed.ShouldContain("data.pak");
        result.Added.ShouldContain("new.dll");
        result.Removed.ShouldContain("bin/tool.exe");
        InstallVerificationService.Summarize(result).ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_game_with_no_recorded_hash_has_no_baseline_and_can_record_one()
    {
        var folder = NewGame("a");

        (await _verifier.VerifyAsync(GameAt(folder, null))).Status.ShouldBe(VerificationStatus.NoBaseline);
    }

    [Fact]
    public async Task A_missing_folder_is_reported_not_thrown()
    {
        var result = await _verifier.VerifyAsync(GameAt(Path.Combine(_root, "nowhere"), "tree:blake3:" + new string('a', 64)));

        result.Status.ShouldBe(VerificationStatus.FolderMissing);
    }

    [Fact]
    public async Task The_overlay_replaces_the_steam_api_writes_settings_and_the_base_still_verifies()
    {
        var folder = NewGame("a");
        var baseHash = await HashAsync(folder);
        var game = GameAt(folder, baseHash);
        var provider = Provider();

        var plan = await provider.PlanAsync(game, new GameRuntimeProfile { PlayerName = "Yasir", SteamId = "76561197960287930" });
        plan.Safety.ShouldBe(OverlaySafety.Automatic);

        var result = await provider.ApplyAsync(game, plan);

        result.Succeeded.ShouldBeTrue(result.Error);
        result.OverlayTreeHash.ShouldStartWith("overlay:");
        File.ReadAllBytes(Path.Combine(folder, "steam_api64.dll")).ShouldNotBe(OriginalApi);

        var settings = await File.ReadAllTextAsync(Path.Combine(folder, "steam_settings", "configs.user.ini"));
        settings.ShouldContain("account_name=Yasir");
        settings.ShouldContain("account_steamid=76561197960287930");
        (await File.ReadAllTextAsync(Path.Combine(folder, "steam_settings", "steam_appid.txt"))).Trim().ShouldBe("480");
        (await File.ReadAllTextAsync(Path.Combine(folder, "steam_settings", "configs.app.ini"))).ShouldContain("unlock_all=1");

        // The base's identity is unchanged: the replaced file counts as its original, the added files not at all
        var verified = await _verifier.VerifyAsync(game);
        verified.Status.ShouldBe(VerificationStatus.Verified, verified.Message);
        verified.OverlayFiles.ShouldBeGreaterThan(0);
        provider.Current(game)!.Provider.ShouldBe(LapisGbeOverlayProvider.ProviderKey);
    }

    [Fact]
    public async Task Two_peers_with_different_overlays_still_share_one_base_hash()
    {
        var a = NewGame("peer-a");
        var b = NewGame("peer-b");
        var baseHash = await HashAsync(a);
        (await HashAsync(b)).ShouldBe(baseHash);

        var provider = Provider();

        foreach (var (folder, name, dlc) in new[] { (a, "Alice", true), (b, "Bob", false) })
        {
            var game = GameAt(folder, null);
            var plan = await provider.PlanAsync(game, new GameRuntimeProfile { PlayerName = name, UnlockAllDlc = dlc, Sandbox = !dlc });
            (await provider.ApplyAsync(game, plan)).Succeeded.ShouldBeTrue();
        }

        // The folders differ on disk...
        File.ReadAllText(Path.Combine(a, "steam_settings", "configs.user.ini")).ShouldNotBe(File.ReadAllText(Path.Combine(b, "steam_settings", "configs.user.ini")));

        // ...but both are the same base
        var resultA = await _verifier.VerifyAsync(GameAt(a, baseHash));
        var resultB = await _verifier.VerifyAsync(GameAt(b, baseHash));

        resultA.Status.ShouldBe(VerificationStatus.Verified, resultA.Message);
        resultB.Status.ShouldBe(VerificationStatus.Verified, resultB.Message);
        resultA.Actual.ShouldBe(resultB.Actual);
    }

    [Fact]
    public async Task Removing_the_overlay_restores_the_original_files_byte_for_byte()
    {
        var folder = NewGame("a");
        var baseHash = await HashAsync(folder);
        var game = GameAt(folder, baseHash);
        var provider = Provider();

        await provider.ApplyAsync(game, await provider.PlanAsync(game, new GameRuntimeProfile()));
        (await provider.RemoveAsync(game)).Succeeded.ShouldBeTrue();

        File.ReadAllBytes(Path.Combine(folder, "steam_api64.dll")).ShouldBe(OriginalApi);
        Directory.Exists(Path.Combine(folder, "steam_settings")).ShouldBeFalse();
        provider.Current(game).ShouldBeNull();
        (await HashAsync(folder)).ShouldBe(baseHash);
    }

    [Fact]
    public async Task A_change_to_a_base_file_is_still_caught_with_an_overlay_on()
    {
        var folder = NewGame("a");
        var game = GameAt(folder, await HashAsync(folder));
        var provider = Provider();

        await provider.ApplyAsync(game, await provider.PlanAsync(game, new GameRuntimeProfile()));
        File.WriteAllBytes(Path.Combine(folder, "data.pak"), [7, 7]);

        var result = await _verifier.VerifyAsync(game);

        result.Status.ShouldBe(VerificationStatus.Mismatch);
        result.Changed.ShouldContain("data.pak");
    }

    [Theory]
    [InlineData("Denuvo", null)]
    [InlineData(null, "EasyAntiCheat")]
    [InlineData(null, "BattlEye")]
    public async Task The_provider_refuses_a_game_whose_store_page_shows_Denuvo_or_a_kernel_anti_cheat(string? drm, string? antiCheat)
    {
        var folder = NewGame("a");
        var protection = new ProtectionInfo(drm == null ? [] : [drm], antiCheat == null ? [] : [antiCheat]);
        var game = GameAt(folder, null, protection);
        var provider = Provider();

        var plan = await provider.PlanAsync(game, new GameRuntimeProfile());
        var result = await provider.ApplyAsync(game, plan);

        plan.Safety.ShouldBe(OverlaySafety.Blocked);
        result.Succeeded.ShouldBeFalse();
        File.ReadAllBytes(Path.Combine(folder, "steam_api64.dll")).ShouldBe(OriginalApi);
        Directory.Exists(Path.Combine(folder, "steam_settings")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("EasyAntiCheat/EasyAntiCheat_EOS.exe")]
    [InlineData("BattlEye/BEService.exe")]
    [InlineData("denuvo64.dll")]
    public async Task The_provider_refuses_a_game_whose_files_give_the_protection_away_even_if_the_store_said_nothing(string marker)
    {
        var folder = NewGame("a", extra: marker);
        var game = GameAt(folder, null);
        var provider = Provider();

        var plan = await provider.PlanAsync(game, new GameRuntimeProfile());

        plan.Safety.ShouldBe(OverlaySafety.Blocked);
        (await provider.ApplyAsync(game, plan)).Succeeded.ShouldBeFalse();
        File.ReadAllBytes(Path.Combine(folder, "steam_api64.dll")).ShouldBe(OriginalApi);
    }

    [Fact]
    public async Task A_forged_Automatic_plan_for_a_protected_game_is_still_refused_when_applied()
    {
        var folder = NewGame("a", extra: "BattlEye/BEService.exe");
        var game = GameAt(folder, null);
        var forged = new OverlayPlan(LapisGbeOverlayProvider.ProviderKey, OverlaySafety.Automatic, "trust me", [new OverlayFileChange("steam_api64.dll", true)]);

        var result = await Provider().ApplyAsync(game, forged);

        result.Succeeded.ShouldBeFalse();
        File.ReadAllBytes(Path.Combine(folder, "steam_api64.dll")).ShouldBe(OriginalApi);
    }

    [Fact]
    public async Task A_game_with_no_steam_api_is_not_applicable_and_one_without_gbe_files_is_not_configured()
    {
        var plain = NewGame("plain", steamApi: false);
        var provider = Provider();

        (await provider.PlanAsync(GameAt(plain, null), new GameRuntimeProfile())).Safety.ShouldBe(OverlaySafety.NotApplicable);

        var unconfigured = new LapisGbeOverlayProvider(new FolderGbeBinarySource(() => Path.Combine(_root, "no-binaries")), _hasher);

        unconfigured.IsConfigured.ShouldBeFalse();
        (await unconfigured.PlanAsync(GameAt(NewGame("b"), null), new GameRuntimeProfile())).Safety.ShouldBe(OverlaySafety.Blocked);
    }

    [Fact]
    public async Task Settings_the_game_already_has_are_left_alone()
    {
        var folder = NewGame("a");
        Directory.CreateDirectory(Path.Combine(folder, "steam_settings"));
        File.WriteAllText(Path.Combine(folder, "steam_settings", "configs.user.ini"), "[user::general]\naccount_name=Theirs\n");
        var game = GameAt(folder, null);
        var provider = Provider();

        await provider.ApplyAsync(game, await provider.PlanAsync(game, new GameRuntimeProfile { PlayerName = "Mine" }));

        File.ReadAllText(Path.Combine(folder, "steam_settings", "configs.user.ini")).ShouldContain("Theirs");
    }
}
