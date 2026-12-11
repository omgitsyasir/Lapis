namespace Lapis.Launcher.Core.Saves;

/// <summary>How a snapshot relates to the save this device last had.</summary>
public enum SnapshotRelation
{
    /// <summary>It is the save this device already has.</summary>
    Same,

    /// <summary>It descends from this device's save: taking it loses nothing.</summary>
    Ahead,

    /// <summary>This device's save descends from it: it's older.</summary>
    Behind,

    /// <summary>Neither descends from the other: two devices saved from the same parent. Both are kept.</summary>
    Diverged,

    /// <summary>There is no save here yet.</summary>
    NoLocal,
}

/// <param name="Id">The snapshot's id.</param>
/// <param name="ParentId">The snapshot its device had when it saved this one; null for the first.</param>
public sealed record LineageNode(string Id, string? ParentId, string? DeviceId, DateTime SavedOn);

/// <summary>
/// A game's save lineage across devices (device id + parent snapshot, as the server's save branches keep it).
/// Pure: given the snapshots a peer set holds, says whether one is ahead of, behind or diverged from the save a
/// device has. A diverged snapshot is copied aside, never overwritten or deleted.
/// </summary>
public sealed class SaveLineageGraph
{
    private readonly Dictionary<string, LineageNode> _nodes;

    public SaveLineageGraph(IEnumerable<LineageNode> nodes)
        => _nodes = nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    public IReadOnlyCollection<LineageNode> Nodes => _nodes.Values;

    /// <summary>The ids from <paramref name="id"/> back to the first snapshot (itself first). A cycle ends the walk.</summary>
    public IReadOnlyList<string> Ancestry(string id)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = id;

        while (current != null && seen.Add(current))
        {
            chain.Add(current);
            current = _nodes.TryGetValue(current, out var node) ? node.ParentId : null;
        }

        return chain;
    }

    public SnapshotRelation Relate(string? localHeadId, string candidateId)
    {
        if (localHeadId == null)
            return SnapshotRelation.NoLocal;

        if (string.Equals(localHeadId, candidateId, StringComparison.Ordinal))
            return SnapshotRelation.Same;

        if (Ancestry(candidateId).Contains(localHeadId, StringComparer.Ordinal))
            return SnapshotRelation.Ahead;

        if (Ancestry(localHeadId).Contains(candidateId, StringComparer.Ordinal))
            return SnapshotRelation.Behind;

        return SnapshotRelation.Diverged;
    }

    /// <summary>The leaves: snapshots nothing else descends from. More than one means the devices diverged.</summary>
    public IReadOnlyList<LineageNode> Heads()
    {
        var parents = _nodes.Values.Select(n => n.ParentId).Where(p => p != null).ToHashSet(StringComparer.Ordinal);
        return _nodes.Values.Where(n => !parents.Contains(n.Id)).OrderByDescending(n => n.SavedOn).ToList();
    }

    /// <summary>A snapshot id: <c>{yyyyMMddTHHmmssfff}Z-{device}</c> (the device made file-name safe, no dashes).</summary>
    public static string IdFor(DateTime savedOn, string deviceId) => $"{savedOn.ToUniversalTime():yyyyMMddTHHmmssfff}Z-{Safe(deviceId)}";

    /// <summary>Snapshot file names carry their lineage: <c>{id}~{parent id or 0}.zip</c>.</summary>
    public static string FileName(DateTime savedOn, string deviceId, string? parentId)
        => $"{IdFor(savedOn, deviceId)}~{(string.IsNullOrEmpty(parentId) ? "0" : parentId)}.zip";

    /// <summary>Reads a name made by <see cref="FileName"/>.</summary>
    public static LineageNode? ParseFileName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var tilde = name.IndexOf('~');

        if (tilde < 20 || name[18] != 'Z' || name[19] != '-')
            return null;

        if (!DateTime.TryParseExact(name[..18], "yyyyMMddTHHmmssfff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var savedOn))
            return null;

        var parent = name[(tilde + 1)..];
        return new LineageNode(name[..tilde], parent == "0" || parent.Length == 0 ? null : parent, name[20..tilde], savedOn);
    }

    private static string Safe(string value) => new(value.Where(char.IsAsciiLetterOrDigit).Take(24).ToArray());
}
