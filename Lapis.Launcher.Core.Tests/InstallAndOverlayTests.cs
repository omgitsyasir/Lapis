using System.Security.Cryptography;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Core.Tests.Support;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public sealed class Sha256FileHasher : IFileHasher
{
    public async Task<(string Blake3, long Size)> HashFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return (Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length);
    }
}

public sealed class OverlayLayerTests : IDisposable
{
    private readonly TempFolder _game = new();
    private readonly OverlayLayerWriter _writer = new(new Sha256FileHasher());

    public void Dispose() => _game.Dispose();

    [Fact]
    public async Task Replacing_a_file_keeps_the_original_and_records_its_hash()
    {
        _game.File("steam_api64.dll", [9, 9, 9]);

        var manifest = await _writer.ApplyAsync(_game.Path, "gbe", "1.0",
        [
            OverlayFileSource.FromText("steam_api64.dll", "emulator"),
            OverlayFileSource.FromText("steam_settings/steam_appid.txt", "480"),
        ]);

        manifest.Replaced.ShouldHaveSingleItem().Path.ShouldBe("steam_api64.dll");
        manifest.Added.ShouldHaveSingleItem().Path.ShouldBe("steam_settings/steam_appid.txt");
        manifest.Replaced[0].OriginalSize.ShouldBe(3);
        manifest.Replaced[0].OriginalBlake3.ShouldBe(Convert.ToHexStringLower(SHA256.HashData([9, 9, 9])));

        File.ReadAllText(Path.Combine(_game.Path, "steam_api64.dll")).ShouldBe("emulator");
        File.ReadAllBytes(Path.Combine(_game.Path, ".lapis-vanilla", "files", "steam_api64.dll")).ShouldBe(new byte[] { 9, 9, 9 });
        OverlayLayerWriter.Read(_game.Path, "gbe")!.Files.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Applying_again_keeps_the_first_original_not_the_emulator()
    {
        _game.File("steam_api64.dll", [9, 9, 9]);

        await _writer.ApplyAsync(_game.Path, "gbe", "1.0", [OverlayFileSource.FromText("steam_api64.dll", "v1")]);
        var again = await _writer.ApplyAsync(_game.Path, "gbe", "1.1", [OverlayFileSource.FromText("steam_api64.dll", "v2")]);

        again.Replaced.ShouldHaveSingleItem().OriginalSize.ShouldBe(3);
        File.ReadAllBytes(Path.Combine(_game.Path, ".lapis-vanilla", "files", "steam_api64.dll")).ShouldBe(new byte[] { 9, 9, 9 });
        File.ReadAllText(Path.Combine(_game.Path, "steam_api64.dll")).ShouldBe("v2");
    }

    [Fact]
    public async Task Removing_an_overlay_puts_the_originals_back_and_deletes_what_it_added()
    {
        _game.File("steam_api64.dll", [9, 9, 9]);

        await _writer.ApplyAsync(_game.Path, "gbe", null,
        [
            OverlayFileSource.FromText("steam_api64.dll", "emulator"),
            OverlayFileSource.FromText("steam_settings/steam_appid.txt", "480"),
        ]);

        _writer.Remove(_game.Path, "gbe").ShouldBe(2);

        File.ReadAllBytes(Path.Combine(_game.Path, "steam_api64.dll")).ShouldBe(new byte[] { 9, 9, 9 });
        File.Exists(Path.Combine(_game.Path, "steam_settings", "steam_appid.txt")).ShouldBeFalse();
        OverlayLayerWriter.Read(_game.Path, "gbe").ShouldBeNull();
    }

    [Fact]
    public async Task A_path_that_leaves_the_game_folder_is_refused_before_anything_changes()
    {
        _game.File("keep.txt");

        await Should.ThrowAsync<OverlayException>(() => _writer.ApplyAsync(_game.Path, "gbe", null,
        [
            OverlayFileSource.FromText("ok.txt", "x"),
            OverlayFileSource.FromText("../outside.txt", "x"),
        ]));

        File.Exists(Path.Combine(_game.Path, "ok.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task Another_overlays_file_is_never_taken_over()
    {
        await _writer.ApplyAsync(_game.Path, "first", null, [OverlayFileSource.FromText("steam_api64.dll", "one")]);

        var ex = await Should.ThrowAsync<OverlayException>(() => _writer.ApplyAsync(_game.Path, "second", null, [OverlayFileSource.FromText("steam_api64.dll", "two")]));

        ex.Message.ShouldContain("first");
    }

    [Fact]
    public async Task The_overlay_manifest_and_originals_live_under_the_vanilla_folder_the_tree_hash_skips()
    {
        _game.File("steam_api64.dll", [1]);
        await _writer.ApplyAsync(_game.Path, "gbe", null, [OverlayFileSource.FromText("steam_api64.dll", "x")]);

        OverlayLayerWriter.ManifestPath(_game.Path, "gbe").ShouldStartWith(Path.Combine(_game.Path, ".lapis-vanilla"));
        OverlayLayerWriter.VanillaFolder.ShouldBe(".lapis-vanilla");
    }

    [Fact]
    public async Task Drift_names_the_overlay_files_that_changed_or_vanished()
    {
        var manifest = await _writer.ApplyAsync(_game.Path, "gbe", null,
        [
            OverlayFileSource.FromText("a.txt", "a"),
            OverlayFileSource.FromText("b.txt", "b"),
        ]);

        (await _writer.CheckAsync(_game.Path, manifest)).IsIntact.ShouldBeTrue();

        File.WriteAllText(Path.Combine(_game.Path, "a.txt"), "changed");
        File.Delete(Path.Combine(_game.Path, "b.txt"));

        var drift = await _writer.CheckAsync(_game.Path, manifest);
        drift.Changed.ShouldBe(["a.txt"]);
        drift.Missing.ShouldBe(["b.txt"]);
    }

    [Fact]
    public async Task The_overlay_tree_hash_does_not_depend_on_apply_time()
    {
        var first = await _writer.ApplyAsync(_game.Path, "gbe", "1", [OverlayFileSource.FromText("a.txt", "a")]);
        await Task.Delay(20);
        var second = await _writer.ApplyAsync(_game.Path, "gbe", "1", [OverlayFileSource.FromText("a.txt", "a")]);

        second.TreeHash.ShouldBe(first.TreeHash);
        first.TreeHash.ShouldStartWith("overlay:");
    }
}

public sealed class FakeModes : IFileModes
{
    public Dictionary<string, UnixFileMode> Modes { get; } = new();

    public bool IsSupported { get; init; } = true;

    public UnixFileMode Get(string path) => Modes.GetValueOrDefault(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

    public void Set(string path, UnixFileMode mode) => Modes[path] = mode;
}

public sealed class PosixExecutableBitsTests : IDisposable
{
    private readonly TempFolder _game = new();

    public void Dispose() => _game.Dispose();

    private static readonly byte[] Elf = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0, 0, 0];

    [Fact]
    public void Programs_get_their_execute_bits_back_and_data_files_do_not()
    {
        var elf = _game.File("bin/game.x86_64", Elf);
        var script = _game.File("start.sh", "#!/bin/sh\necho hi"u8.ToArray());
        var data = _game.File("data/level.pak", Elf);
        var text = _game.File("readme.txt", "hello"u8.ToArray());
        var library = _game.File("libfoo.so", Elf);
        var modes = new FakeModes();

        var changed = PosixExecutableBits.Restore(_game.Path, modes: modes);

        changed.ShouldContain("bin/game.x86_64");
        changed.ShouldContain("start.sh");
        changed.ShouldNotContain("data/level.pak");
        changed.ShouldNotContain("readme.txt");
        changed.ShouldNotContain("libfoo.so");
        (modes.Modes[elf] & UnixFileMode.UserExecute).ShouldNotBe((UnixFileMode)0);
        (modes.Modes[script] & UnixFileMode.UserExecute).ShouldNotBe((UnixFileMode)0);
        modes.Modes.ContainsKey(data).ShouldBeFalse();
        modes.Modes.ContainsKey(text).ShouldBeFalse();
        modes.Modes.ContainsKey(library).ShouldBeFalse();
    }

    [Fact]
    public void A_listed_program_gets_the_bit_whatever_it_is_called()
    {
        _game.File("Game", [1, 2, 3]);
        var modes = new FakeModes();

        PosixExecutableBits.Restore(_game.Path, ["Game"], modes).ShouldBe(["Game"]);
    }

    [Fact]
    public void The_vanilla_folder_is_left_alone()
    {
        _game.File(".lapis-vanilla/files/run.sh", "#!/bin/sh"u8.ToArray());
        var modes = new FakeModes();

        PosixExecutableBits.Restore(_game.Path, modes: modes).ShouldBeEmpty();
    }

    [Fact]
    public void Off_Unix_nothing_is_touched()
    {
        _game.File("run.sh", "#!/bin/sh"u8.ToArray());
        var modes = new FakeModes { IsSupported = false };

        PosixExecutableBits.Restore(_game.Path, modes: modes).ShouldBeEmpty();
        PosixExecutableBits.Ensure(Path.Combine(_game.Path, "run.sh"), modes).ShouldBeFalse();
    }

    [Fact]
    public void Ensure_adds_the_bit_once()
    {
        var program = _game.File("run.sh", "#!/bin/sh"u8.ToArray());
        var modes = new FakeModes();

        PosixExecutableBits.NeedsBits(program, modes).ShouldBeTrue();
        PosixExecutableBits.Ensure(program, modes).ShouldBeTrue();
        PosixExecutableBits.Ensure(program, modes).ShouldBeFalse();
        PosixExecutableBits.NeedsBits(program, modes).ShouldBeFalse();
    }
}

public sealed class PrefixSavePathTests
{
    private static readonly string Prefix = Path.Combine(Path.GetTempPath(), "pfx");

    [Fact]
    public void Windows_profile_variables_expand_into_the_prefix_in_any_case()
    {
        var local = PrefixSavePaths.Translate(@"%LOCALAPPDATA%\Game\save.dat", Prefix, "steamuser");
        var roaming = PrefixSavePaths.Translate("%appdata%/Game", Prefix, "steamuser");

        local.ShouldBe(Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Local", "Game", "save.dat"));
        roaming.ShouldBe(Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Roaming", "Game"));
    }

    [Fact]
    public void An_unknown_variable_stays_as_it_is()
        => PrefixSavePaths.Translate(@"%WHATEVER%\x", Prefix, "steamuser").ShouldContain("%WHATEVER%");

    [Fact]
    public void Folding_gives_the_portable_form_other_devices_share()
    {
        var inPrefix = Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Local", "Game", "save.dat");

        PrefixSavePaths.Fold(inPrefix, Prefix, "steamuser").ShouldBe("%LOCALAPPDATA%/Game/save.dat");
    }

    [Fact]
    public void Translating_then_folding_round_trips()
    {
        var translated = PrefixSavePaths.Translate(@"%APPDATA%\Studio\Game\slot1.sav", Prefix, "deck");

        PrefixSavePaths.Fold(translated, Prefix, "deck").ShouldBe("%APPDATA%/Studio/Game/slot1.sav");
    }

    [Fact]
    public void A_path_outside_the_prefix_is_unchanged()
        => PrefixSavePaths.Fold("/home/deck/saves/a.sav", Prefix, "steamuser").ShouldBe("/home/deck/saves/a.sav");
}

public sealed class InstallInspectorTests : IDisposable
{
    private readonly TempFolder _game = new();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void The_game_program_is_found_and_the_installer_is_not()
    {
        _game.File("MyGame.exe", FakeDriver.Pe());
        _game.File("unins000.exe", FakeDriver.Pe());
        _game.File("vcredist_x64.exe", FakeDriver.Pe());
        _game.File("_CommonRedist/dotnet/setup.exe", FakeDriver.Pe());

        var inspection = InstallInspector.Inspect(_game.Path, "My Game");

        inspection.Primary!.RelativePath.ShouldBe("MyGame.exe");
        inspection.Executables.Select(e => e.RelativePath).ShouldNotContain("unins000.exe");
        inspection.Executables.Select(e => e.RelativePath).ShouldNotContain("vcredist_x64.exe");
    }

    [Fact]
    public void Steam_api_files_and_the_app_id_are_reported()
    {
        _game.File("game.exe", FakeDriver.Pe());
        _game.File("bin/steam_api64.dll", FakeDriver.Pe());
        _game.File("steam_appid.txt", "480"u8.ToArray());

        var inspection = InstallInspector.Inspect(_game.Path, "Game");

        inspection.UsesSteamApi.ShouldBeTrue();
        inspection.SteamApiFiles.ShouldBe(["bin/steam_api64.dll"]);
        inspection.SteamAppId.ShouldBe(480);
    }

    [Theory]
    [InlineData("EasyAntiCheat/EasyAntiCheat_EOS.exe", "EasyAntiCheat")]
    [InlineData("BattlEye/BEService.exe", "BattlEye")]
    public void Anti_cheat_files_block_an_automatic_overlay(string marker, string name)
    {
        _game.File("game.exe", FakeDriver.Pe());
        _game.File("steam_api64.dll", FakeDriver.Pe());
        _game.File(marker, FakeDriver.Pe());

        var inspection = InstallInspector.Inspect(_game.Path, "Game");

        inspection.Protection.AntiCheat.ShouldContain(a => a.Contains(name, StringComparison.OrdinalIgnoreCase));
        inspection.Protection.BlocksAutomaticOverlay.ShouldBeTrue();
    }

    [Fact]
    public void Denuvo_files_are_recognised()
    {
        _game.File("game.exe", FakeDriver.Pe());
        _game.File("denuvo64.dll", FakeDriver.Pe());

        InstallInspector.Inspect(_game.Path, "Game").Protection.BlocksAutomaticOverlay.ShouldBeTrue();
    }

    [Fact]
    public void A_plain_folder_has_no_protection()
    {
        _game.File("game.exe", FakeDriver.Pe());
        _game.File("steam_api64.dll", FakeDriver.Pe());

        InstallInspector.Inspect(_game.Path, "Game").Protection.BlocksAutomaticOverlay.ShouldBeFalse();
    }

    [Fact]
    public void What_the_store_said_and_what_the_files_show_are_merged()
    {
        var merged = InstallInspector.Merge(new ProtectionInfo(["SteamStub"], []), new ProtectionInfo([], ["BattlEye"]));

        merged.Drm.ShouldContain("SteamStub");
        merged.AntiCheat.ShouldContain("BattlEye");
        merged.BlocksAutomaticOverlay.ShouldBeTrue();
    }

    [Fact]
    public void A_linux_program_is_recognised_by_its_ELF_header()
    {
        _game.File("run", [0x7F, (byte)'E', (byte)'L', (byte)'F', .. new byte[6000]]);

        InstallInspector.Inspect(_game.Path, "Game").Primary!.Platform.ShouldBe(ExecutablePlatform.Linux);
    }
}
