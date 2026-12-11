using System.Security.Cryptography;
using System.Text;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>
/// Names on the mesh. A game's share is named by its base layer's tree hash (<c>t-{40 hex}</c>), so two peers
/// holding the same build offer it under the same name and a pull's auto-sources find them all: identity is
/// hashes, never titles or version strings.
/// </summary>
public static class P2PNames
{
    public const string TreeHashPrefix = "tree:blake3:";
    private const int HashChars = 40;

    /// <summary>The share for a <c>tree:blake3:{hex}</c> hash; null when it isn't one.</summary>
    public static string? ShareFor(string? treeHash)
    {
        if (treeHash == null || !treeHash.StartsWith(TreeHashPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var hex = treeHash[TreeHashPrefix.Length..].ToLowerInvariant();
        return hex.Length >= HashChars && hex.All(Uri.IsHexDigit) ? "t-" + hex[..HashChars] : null;
    }

    /// <summary>Whether <paramref name="shareName"/> names <paramref name="treeHash"/>.</summary>
    public static bool IsShareOf(string shareName, string? treeHash) => ShareFor(treeHash) is { } expected && string.Equals(expected, shareName, StringComparison.Ordinal);

    /// <summary>The hex prefix a share name carries, or null for a name that isn't one of ours.</summary>
    public static string? HashPrefixOf(string shareName)
        => shareName.StartsWith("t-", StringComparison.Ordinal) && shareName.Length == 2 + HashChars && shareName[2..].All(Uri.IsHexDigit) ? shareName[2..] : null;

    /// <summary>The service a co-op host exposes a game's ports as (a DNS label).</summary>
    public static string CoopService(string catalogKey) => "coop-" + Short(catalogKey);

    /// <summary>The share a device keeps a game's save snapshots in.</summary>
    public static string SaveShare(string canonicalId) => "sv-" + Short(canonicalId);

    private static string Short(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant()))).ToLowerInvariant()[..24];
}
