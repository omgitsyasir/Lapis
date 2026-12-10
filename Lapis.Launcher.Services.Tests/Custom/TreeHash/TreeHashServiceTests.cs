using System.Text;
using Lapis.Launcher.Services.Custom.TreeHash;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.Services.Tests.Custom.TreeHash;

public sealed class TreeHashServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lapis-tree-" + Guid.NewGuid().ToString("N"));
    private readonly TreeHashService _service = new();

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string SampleGame(string name)
    {
        var folder = Folder(name);
        Write(folder, "Game.exe", "game");
        Write(folder, "data/a.pak", "aaa");
        Write(folder, "data/b.pak", "bbb");
        return folder;
    }

    [Fact]
    public async Task The_same_files_hash_the_same_whatever_their_order_or_timestamps()
    {
        var first = SampleGame("first");

        var second = Folder("second");
        Write(second, "data/b.pak", "bbb");
        Write(second, "Game.exe", "game");
        Write(second, "data/a.pak", "aaa");
        File.SetLastWriteTimeUtc(Path.Combine(second, "Game.exe"), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        (await _service.ComputeAsync(first)).Root.ShouldBe((await _service.ComputeAsync(second)).Root);
    }

    [Fact]
    public async Task Adding_changing_or_removing_a_file_changes_the_root_and_shows_in_the_diff()
    {
        var folder = SampleGame("game");
        var before = await _service.ComputeAsync(folder);

        Write(folder, "data/c.pak", "ccc");
        var added = await _service.ComputeAsync(folder);
        added.Root.ShouldNotBe(before.Root);
        TreeHashService.Compare(before, added).ShouldBe(new TreeDiff(["data/c.pak"], [], []), new TreeDiffComparer());

        // Same size, different bytes: a patched binary
        Write(folder, "Game.exe", "GAME");
        var patched = await _service.ComputeAsync(folder);
        patched.Root.ShouldNotBe(added.Root);
        TreeHashService.Compare(added, patched).Changed.ShouldBe(["Game.exe"]);

        File.Delete(Path.Combine(folder, "data", "c.pak"));
        Write(folder, "Game.exe", "game");
        var restored = await _service.ComputeAsync(folder);
        restored.Root.ShouldBe(before.Root);
        TreeHashService.Compare(patched, restored).Removed.ShouldBe(["data/c.pak"]);
    }

    [Fact]
    public async Task Built_in_exclusions_never_change_the_root()
    {
        var folder = SampleGame("game");
        var before = await _service.ComputeAsync(folder);

        Write(folder, ".lancommander/1/Manifest.yml", "Title: Game");
        Write(folder, ".lapis-vanilla/Game.exe", "original");
        Write(folder, ".lapispacker/lapis.json", "{}");
        Write(folder, "lapis_manifest.json", "{\"generatedOn\":\"later\"}");
        await _service.WriteAsync(folder, before);

        (await _service.ComputeAsync(folder)).Root.ShouldBe(before.Root);
    }

    [Fact]
    public async Task Caller_exclusions_skip_saves_and_overlays_and_are_part_of_the_root()
    {
        var folder = SampleGame("game");
        var plain = await _service.ComputeAsync(folder);

        // A pattern that matches nothing still changes the root: two sides excluding differently disagree visibly
        var withPattern = await _service.ComputeAsync(folder, new TreeHashOptions { Exclude = ["Saves/"] });
        withPattern.Root.ShouldNotBe(plain.Root);
        withPattern.Exclude.ShouldContain("saves/");

        Write(folder, "SAVES/slot1.sav", "save");
        Write(folder, "mods/overlay.dll", "overlay");
        Write(folder, "logs/deep/run.log", "log");

        var excluded = await _service.ComputeAsync(folder, new TreeHashOptions { Exclude = ["saves/", "mods/overlay.dll", "**/*.LOG"] });
        excluded.Entries.Select(e => e.Path).ShouldBe(["Game.exe", "data/a.pak", "data/b.pak"]);
    }

    [Fact]
    public async Task A_directory_only_pattern_leaves_a_file_of_that_name()
    {
        var folder = SampleGame("game");
        Write(folder, "saves", "a file, not a folder");

        var tree = await _service.ComputeAsync(folder, new TreeHashOptions { Exclude = ["saves/"] });

        tree.Entries.Select(e => e.Path).ShouldContain("saves");
    }

    [Fact]
    public async Task Hidden_files_and_dot_files_are_hashed()
    {
        var folder = SampleGame("game");
        Write(folder, ".hidden/config.cfg", "cfg");
        Write(folder, "system.dat", "sys");

        if (OperatingSystem.IsWindows())
            File.SetAttributes(Path.Combine(folder, "system.dat"), FileAttributes.Hidden | FileAttributes.System);

        var tree = await _service.ComputeAsync(folder);

        tree.Entries.Select(e => e.Path).ShouldContain(".hidden/config.cfg");
        tree.Entries.Select(e => e.Path).ShouldContain("system.dat");
    }

    [Fact]
    public async Task Decomposed_names_are_hashed_as_composed()
    {
        var nfd = Folder("nfd");
        Write(nfd, "Café.txt", "x");
        var nfc = Folder("nfc");
        Write(nfc, "Café.txt", "x");

        var tree = await _service.ComputeAsync(nfd);

        tree.Entries.Single().Path.ShouldBe("Café.txt");
        tree.Root.ShouldBe((await _service.ComputeAsync(nfc)).Root);
    }

    [Fact]
    public async Task Two_names_that_are_the_same_once_composed_stop_the_hash()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return; // macOS normalizes names itself

        var folder = Folder("both");
        Write(folder, "Café.txt", "decomposed");
        Write(folder, "Café.txt", "composed");

        var error = await Should.ThrowAsync<TreeHashException>(() => _service.ComputeAsync(folder));

        error.Issues.ShouldContain(i => i.Code == "nfc-collision");
    }

    [Fact]
    public async Task Names_Windows_cant_hold_are_warnings()
    {
        if (OperatingSystem.IsWindows())
            return; // can't create them here

        var folder = SampleGame("game");
        Write(folder, "trailing.", "x");
        Write(folder, "data/A.pak", "AAA");

        var tree = await _service.ComputeAsync(folder);

        tree.Issues.ShouldNotBeNull();
        tree.Issues.ShouldContain(i => i.Code == "not-portable" && i.Path == "trailing.");
        tree.Issues.ShouldContain(i => i.Code == "case-collision" && i.Path == "data/A.pak");
    }

    [Fact]
    public async Task Links_are_recorded_by_target_and_never_followed()
    {
        var folder = SampleGame("game");
        var outside = Folder("outside");
        Write(outside, "big.bin", "outside the tree");

        try
        {
            Directory.CreateSymbolicLink(Path.Combine(folder, "linked"), "../outside");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without Developer Mode can't create links
        }

        var tree = await _service.ComputeAsync(folder);
        var link = tree.Entries.Single(e => e.Path == "linked");

        link.Link.ShouldBe("../outside");
        link.Size.ShouldBe(Encoding.UTF8.GetByteCount("../outside"));
        link.Blake3.ShouldBe(Blake3.Hasher.Hash("../outside"u8).ToString());
        tree.Entries.ShouldNotContain(e => e.Path.StartsWith("linked/"));
    }

    [Fact]
    public async Task Lapis_tree_json_round_trips_and_verification_finds_changes()
    {
        var folder = SampleGame("game");
        var tree = await _service.ComputeAsync(folder, new TreeHashOptions { Exclude = ["saves/"], GeneratedBy = "tests" });

        await _service.WriteAsync(folder, tree);

        var read = await _service.ReadAsync(folder);
        read.ShouldNotBeNull();
        read.Root.ShouldBe(tree.Root);
        read.GeneratedBy.ShouldBe("tests");
        read.ComputeRoot().ShouldBe(tree.Root);

        (await _service.VerifyAsync(folder)).Matches.ShouldBeTrue();

        Write(folder, "data/a.pak", "tampered");
        var verification = await _service.VerifyAsync(folder);

        verification.Matches.ShouldBeFalse();
        verification.Diff.Changed.ShouldBe(["data/a.pak"]);
    }

    [Fact]
    public async Task Unchanged_files_reuse_their_hash_only_when_asked()
    {
        var folder = SampleGame("game");
        var tree = await _service.ComputeAsync(folder);
        var fake = new string('0', 64);

        tree.Entries.Single(e => e.Path == "data/a.pak").Blake3 = fake;

        var reused = await _service.ComputeAsync(folder, new TreeHashOptions { Previous = tree, ReuseUnchanged = true });
        reused.Entries.Single(e => e.Path == "data/a.pak").Blake3.ShouldBe(fake);

        var fresh = await _service.ComputeAsync(folder, new TreeHashOptions { Previous = tree });
        fresh.Entries.Single(e => e.Path == "data/a.pak").Blake3.ShouldNotBe(fake);
    }

    [Fact]
    public async Task Executables_and_steam_api_get_fingerprints_outside_the_root()
    {
        var folder = SampleGame("game");
        File.WriteAllBytes(Path.Combine(folder, "Game.exe"), BinaryFingerprintTests.Pe64(steamStub: true));
        File.WriteAllBytes(Path.Combine(folder, "steam_api64.dll"), BinaryFingerprintTests.Pe64(steamStub: false));

        var tree = await _service.ComputeAsync(folder);

        tree.Entries.Single(e => e.Path == "Game.exe").Fingerprint.ShouldBe(new BinaryFingerprint("pe", "x64", "gui", 0x5F5E1000, SteamStub: true, SteamApi: false));
        tree.Entries.Single(e => e.Path == "steam_api64.dll").Fingerprint!.SteamApi.ShouldBeTrue();
        tree.Entries.Single(e => e.Path == "data/a.pak").Fingerprint.ShouldBeNull();
        tree.ComputeRoot().ShouldBe(LapisTreeSpec.ComputeRoot(tree.Entries.Select(e => new TreeEntry(e.Path, e.Kind, e.Size, e.Blake3)), tree.Exclude));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class TreeDiffComparer : IEqualityComparer<TreeDiff>
    {
        public bool Equals(TreeDiff? x, TreeDiff? y)
            => x != null && y != null && x.Added.SequenceEqual(y.Added) && x.Removed.SequenceEqual(y.Removed) && x.Changed.SequenceEqual(y.Changed);

        public int GetHashCode(TreeDiff obj) => 0;
    }
}
