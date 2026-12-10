using System.Text;
using System.Text.Json;
using Lapis.Launcher.Services.Custom.TreeHash;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.Services.Tests.Custom.TreeHash;

/// <summary>
/// The .NET implementation against vectors.json, which reference-go/ (lukechampine.com/blake3, as LapisPacker
/// uses) computed from cases.json without touching a disk. Each tree is written to a folder and walked, so this
/// checks the walk, names, exclusions, order and encoding together, not just the hash function.
/// To add a case: edit cases.json, then <c>go run . ../cases.json ../vectors.json</c> in reference-go/.
/// </summary>
public sealed class TreeHashVectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lapis-tree-vectors-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string> TreeNames()
    {
        var data = new TheoryData<string>();

        foreach (var tree in Vectors.RootElement.GetProperty("trees").EnumerateArray())
            data.Add(tree.GetProperty("name").GetString()!);

        return data;
    }

    private static readonly JsonDocument Vectors = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Custom", "TreeHash", "vectors", "vectors.json")));

    [Fact]
    public void Blake3_matches_the_reference_digests()
    {
        foreach (var digest in Vectors.RootElement.GetProperty("blake3").EnumerateArray())
        {
            var input = Encoding.UTF8.GetBytes(digest.GetProperty("input").GetString()!);

            Blake3.Hasher.Hash(input).ToString().ShouldBe(digest.GetProperty("hex").GetString());
        }
    }

    [Theory]
    [MemberData(nameof(TreeNames))]
    public async Task A_written_tree_hashes_like_the_reference(string name)
    {
        var tree = Vectors.RootElement.GetProperty("trees").EnumerateArray().Single(t => t.GetProperty("name").GetString() == name);
        var expected = tree.GetProperty("expected");
        var folder = Path.Combine(_root, name);

        Directory.CreateDirectory(folder);

        foreach (var file in tree.GetProperty("files").EnumerateArray())
        {
            var path = Path.Combine(folder, file.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar));

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Content(file));
        }

        var exclude = tree.GetProperty("exclude").EnumerateArray().Select(e => e.GetString()!).ToList();
        var result = await new TreeHashService().ComputeAsync(folder, new TreeHashOptions { Exclude = exclude });

        result.Exclude.ShouldBe(expected.GetProperty("exclude").EnumerateArray().Select(e => e.GetString()!).ToList());
        result.Entries.Select(e => (e.Path, e.Size, e.Blake3)).ShouldBe(
            expected.GetProperty("entries").EnumerateArray().Select(e => (e.GetProperty("path").GetString()!, e.GetProperty("size").GetInt64(), e.GetProperty("blake3").GetString()!)).ToList());
        result.Root.ShouldBe(expected.GetProperty("root").GetString());

        // And from the entries alone, as LapisPacker's lapis_tree.json would give them
        LapisTreeSpec.ComputeRoot(result.ToTreeEntries(), result.Exclude).ShouldBe(result.Root);
    }

    private static byte[] Content(JsonElement file)
    {
        if (file.TryGetProperty("base64", out var base64))
            return Convert.FromBase64String(base64.GetString()!);

        if (file.TryGetProperty("repeat", out var repeat))
        {
            repeat.GetString().ShouldBe("mod251");

            var bytes = new byte[file.GetProperty("size").GetInt32()];

            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(i % 251);

            return bytes;
        }

        return Encoding.UTF8.GetBytes(file.TryGetProperty("text", out var text) ? text.GetString()! : "");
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
}
