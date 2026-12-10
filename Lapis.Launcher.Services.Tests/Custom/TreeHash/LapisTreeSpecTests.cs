using System.Text;
using Lapis.Launcher.Services.Custom.TreeHash;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.Services.Tests.Custom.TreeHash;

public sealed class LapisTreeSpecTests
{
    [Fact]
    public void Paths_sort_by_UTF8_bytes_not_UTF16_code_units()
    {
        // U+E000 is EE 80 80 in UTF-8 and U+1F600 F0 9F 98 80, but as UTF-16 the emoji's D83D comes first
        string.CompareOrdinal("", "\U0001F600").ShouldBeGreaterThan(0);
        LapisTreeSpec.CompareUtf8("", "\U0001F600").ShouldBeLessThan(0);

        string[] paths = ["\U0001F600.txt", ".txt", "é.txt", "z/a", "z.a", "z-a", "a.txt", "B.txt"];
        var expected = paths.OrderBy(p => Encoding.UTF8.GetBytes(p), new ByteOrder()).ToList();

        paths.OrderBy(p => p, LapisTreeSpec.Utf8Order).ToList().ShouldBe(expected);
    }

    [Fact]
    public void The_canonical_form_is_exactly_what_the_spec_says()
    {
        var bytes = LapisTreeSpec.EncodeCanonical(
            [
                new TreeEntry("b.txt", TreeEntryKind.File, 3, new string('b', 64)),
                new TreeEntry("a", TreeEntryKind.Link, 4, new string('a', 64)),
            ],
            ["saves/", "lapis_tree.json"]);

        Encoding.UTF8.GetString(bytes).ShouldBe(
            "lapis-tree-v1\n" +
            "x\tlapis_tree.json\n" +
            "x\tsaves/\n" +
            $"l\t4\t{new string('a', 64)}\ta\n" +
            $"f\t3\t{new string('b', 64)}\tb.txt\n");
    }

    [Fact]
    public void Duplicate_paths_and_bad_hashes_are_refused()
    {
        Should.Throw<ArgumentException>(() => LapisTreeSpec.ComputeRoot(
            [new TreeEntry("a", TreeEntryKind.File, 1, new string('a', 64)), new TreeEntry("a", TreeEntryKind.File, 1, new string('a', 64))], []));
        Should.Throw<ArgumentException>(() => LapisTreeSpec.ComputeRoot([new TreeEntry("a", TreeEntryKind.File, 1, new string('A', 64))], []));
    }

    [Theory]
    [InlineData(@"\Saves\\Slot1\", "saves/slot1/")]
    [InlineData("./cache/**", "cache/**")]
    [InlineData("/Config/User.INI", "config/user.ini")]
    [InlineData("  ", "")]
    [InlineData("/", "")]
    [InlineData("Ä/x", "Ä/x")] // only ASCII is case-folded
    public void Patterns_normalize(string pattern, string expected) => LapisTreeSpec.NormalizePattern(pattern).ShouldBe(expected);

    [Theory]
    [InlineData("saves/", "saves/slot.sav", true)]
    [InlineData("saves/", "Saves/slot.sav", true)]
    [InlineData("saves/", "saves", false)]
    [InlineData("saves/", "data/saves/slot.sav", false)]
    [InlineData("**/saves/", "data/saves/slot.sav", true)]
    [InlineData("**/*.log", "run.log", true)]
    [InlineData("**/*.log", "a/b/c/run.LOG", true)]
    [InlineData("*.log", "a/run.log", false)]
    [InlineData("data/*.pak", "data/a.pak", true)]
    [InlineData("data/*.pak", "data/sub/a.pak", false)]
    [InlineData("data/?.pak", "data/ab.pak", false)]
    [InlineData("data/?.txt", "data/\U0001F600.txt", true)]
    [InlineData("cache/**", "cache/a/b.bin", true)]
    [InlineData("a*b*c", "aXXbYYc", true)]
    [InlineData("a*b*c", "aXXbYY", false)]
    public void Exclusions_match(string pattern, string path, bool excluded)
        => new TreeExclusions([pattern]).Excludes(path).ShouldBe(excluded);

    [Theory]
    [InlineData("ok.txt", true)]
    [InlineData("tab\there", false)]
    [InlineData("bell\u0007", false)]
    [InlineData("del\u007F", false)]
    [InlineData("bad�.txt", false)]
    [InlineData("lone\uD800", false)]
    [InlineData("..", false)]
    [InlineData("\U0001F600.txt", true)]
    public void Names_that_cant_be_hashed_everywhere_are_refused(string name, bool valid)
        => LapisTreeSpec.TryNormalizeName(name, out _, out _).ShouldBe(valid);

    [Theory]
    [InlineData("ends.", true)]
    [InlineData("ends ", true)]
    [InlineData("a:b", true)]
    [InlineData("back\\slash", true)]
    [InlineData("CON", true)]
    [InlineData("nul.txt", true)]
    [InlineData("COM1.log", true)]
    [InlineData("COM0.log", false)]
    [InlineData("console.txt", false)]
    [InlineData("fine.txt", false)]
    public void Windows_portability(string name, bool problem)
        => (LapisTreeSpec.WindowsPortabilityProblem(name) != null).ShouldBe(problem);

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}

public sealed class BinaryFingerprintTests
{
    /// <summary>A minimal PE32+ header: x64, GUI subsystem, one section (.bind when <paramref name="steamStub"/>).</summary>
    internal static byte[] Pe64(bool steamStub)
    {
        var bytes = new byte[1024];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x80));
        BitConverter.GetBytes((ushort)0x8664).CopyTo(bytes, 0x84);   // machine
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 0x86);        // sections
        BitConverter.GetBytes(0x5F5E1000u).CopyTo(bytes, 0x88);      // timestamp
        BitConverter.GetBytes((ushort)0xF0).CopyTo(bytes, 0x94);     // optional header size
        BitConverter.GetBytes((ushort)0x20B).CopyTo(bytes, 0x98);    // PE32+
        BitConverter.GetBytes((ushort)2).CopyTo(bytes, 0x98 + 68);   // subsystem: GUI
        Encoding.ASCII.GetBytes(steamStub ? ".bind" : ".text").CopyTo(bytes, 0x98 + 0xF0);
        return bytes;
    }

    [Fact]
    public void Reads_pe_headers()
    {
        BinaryFingerprint.Read("Game.exe", Pe64(steamStub: true)).ShouldBe(new BinaryFingerprint("pe", "x64", "gui", 0x5F5E1000, true, false));
        BinaryFingerprint.Read("steam_api64.dll", Pe64(steamStub: false)).ShouldBe(new BinaryFingerprint("pe", "x64", "gui", 0x5F5E1000, false, true));
    }

    [Fact]
    public void Reads_elf_headers()
    {
        var elf = new byte[64];
        new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 }.CopyTo(elf, 0);
        BitConverter.GetBytes((ushort)62).CopyTo(elf, 18);

        BinaryFingerprint.Read("libsteam_api.so", elf).ShouldBe(new BinaryFingerprint("elf", "x64", null, null, false, true));
    }

    [Fact]
    public void Anything_else_is_unknown()
    {
        BinaryFingerprint.Read("Game.exe", "not a binary"u8).Format.ShouldBe("unknown");
        BinaryFingerprint.Read("Game.exe", []).Format.ShouldBe("unknown");
    }

    [Theory]
    [InlineData("Game.EXE", true)]
    [InlineData("steam_api.dll", true)]
    [InlineData("steam_api64.dll", true)]
    [InlineData("libsteam_api.so", true)]
    [InlineData("steamclient.dll", false)]
    [InlineData("data.pak", false)]
    public void Applies_to_executables_and_steam_api(string name, bool applies) => BinaryFingerprint.Applies(name).ShouldBe(applies);
}
