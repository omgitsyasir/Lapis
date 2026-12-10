using System.Text.Json.Serialization;

namespace Lapis.Launcher.Services.Custom.TreeHash;

/// <summary>
/// <c>lapis_tree.json</c>, at the root of the tree it describes. A record of how <see cref="Root"/> was computed:
/// the effective exclusions and every entry, with metadata (modified times, fingerprints) that's not hashed.
/// The root is recomputed from the entries, never from this file's bytes.
/// </summary>
public sealed class LapisTree
{
    [JsonPropertyName("schema")]
    public string Schema { get; set; } = LapisTreeSpec.Version;

    /// <summary><c>tree:blake3:{hex}</c>.</summary>
    [JsonPropertyName("root")]
    public string Root { get; set; } = "";

    [JsonPropertyName("generatedBy")]
    public string? GeneratedBy { get; set; }

    [JsonPropertyName("generatedOn")]
    public DateTime GeneratedOn { get; set; }

    /// <summary>The effective exclusion patterns (built-ins included), normalized and sorted.</summary>
    [JsonPropertyName("exclude")]
    public List<string> Exclude { get; set; } = new();

    /// <summary>Sorted by path (UTF-8 order).</summary>
    [JsonPropertyName("entries")]
    public List<LapisTreeEntry> Entries { get; set; } = new();

    [JsonPropertyName("issues")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TreeHashIssue>? Issues { get; set; }

    /// <summary>The entries as the root hash sees them.</summary>
    public IEnumerable<TreeEntry> ToTreeEntries() => Entries.Select(e => e.ToTreeEntry());

    /// <summary>Recomputes the root from <see cref="Entries"/> and <see cref="Exclude"/>.</summary>
    public string ComputeRoot() => LapisTreeSpec.ComputeRoot(ToTreeEntries(), Exclude);
}

public sealed class LapisTreeEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("blake3")]
    public string Blake3 { get; set; } = "";

    /// <summary>Not hashed; lets an unchanged file's hash be reused (see <see cref="TreeHashOptions.ReuseUnchanged"/>).</summary>
    [JsonPropertyName("modified")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? Modified { get; set; }

    /// <summary>A link's normalized target; null for files.</summary>
    [JsonPropertyName("link")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; set; }

    [JsonPropertyName("fingerprint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BinaryFingerprint? Fingerprint { get; set; }

    [JsonIgnore]
    public TreeEntryKind Kind => Link == null ? TreeEntryKind.File : TreeEntryKind.Link;

    public TreeEntry ToTreeEntry() => new(Path, Kind, Size, Blake3);
}

public enum TreeHashSeverity
{
    Warning,
    Error,
}

/// <summary>
/// Something about a tree worth knowing. Errors stop a hash (<see cref="TreeHashException"/>); warnings are
/// recorded in <c>lapis_tree.json</c>.
/// </summary>
/// <param name="Code">
/// <c>invalid-name</c>, <c>nfc-collision</c>, <c>unreadable</c>, <c>changed-while-hashing</c> (errors);
/// <c>case-collision</c>, <c>not-portable</c>, <c>absolute-link</c> (warnings).
/// </param>
public sealed record TreeHashIssue(
    [property: JsonConverter(typeof(JsonStringEnumConverter<TreeHashSeverity>))] TreeHashSeverity Severity,
    string Code,
    string Path,
    string Message);

public sealed class TreeHashException(IReadOnlyList<TreeHashIssue> issues)
    : Exception($"The tree can't be hashed: {string.Join("; ", issues.Where(i => i.Severity == TreeHashSeverity.Error).Take(5).Select(i => $"{i.Path}: {i.Message}"))}")
{
    public IReadOnlyList<TreeHashIssue> Issues { get; } = issues;
}

public sealed class TreeHashOptions
{
    /// <summary>Patterns excluded on top of <see cref="LapisTreeSpec.BuiltInExclusions"/>: save folders, overlay files.</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];

    /// <summary>A previous tree of the same folder, for <see cref="ReuseUnchanged"/>.</summary>
    public LapisTree? Previous { get; init; }

    /// <summary>
    /// Reuse <see cref="Previous"/>'s hash for a file with the same size and modified time. Fast, but trusts
    /// timestamps: verification never does it.
    /// </summary>
    public bool ReuseUnchanged { get; init; }

    /// <summary>Files hashed at once; defaults to up to 4.</summary>
    public int MaxParallelism { get; init; }

    /// <summary>Written to <see cref="LapisTree.GeneratedBy"/>.</summary>
    public string? GeneratedBy { get; init; }
}

/// <param name="Added">Paths only in the newer tree.</param>
/// <param name="Removed">Paths only in the older tree.</param>
/// <param name="Changed">Paths in both whose kind, size or hash differ.</param>
public sealed record TreeDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed)
{
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;
}

/// <param name="Expected">The root <c>lapis_tree.json</c> records (null when there's none).</param>
/// <param name="Actual">The root of the folder as it is now.</param>
public sealed record TreeVerification(string? Expected, string Actual, TreeDiff Diff)
{
    public bool Matches => Expected != null && string.Equals(Expected, Actual, StringComparison.Ordinal);
}
