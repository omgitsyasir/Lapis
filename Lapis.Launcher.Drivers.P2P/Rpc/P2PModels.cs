using System.Text.Json;

namespace Lapis.Launcher.Drivers.P2P.Rpc;

/// <summary><c>v1.status</c>.</summary>
public sealed record P2PNodeStatus(string DeviceId, string DeviceName, string Profile, string Version, string Tier, string ControlAddress, int PeersConnected, int PeersTotal, int Transfers);

public sealed record P2PFeature(string Name, string Status);

public sealed record P2PProtocols(string? ControlApi, int EventsSchema);

/// <summary><c>v1.capabilities</c>: what this build of the binary contains (check features, not version strings).</summary>
public sealed record P2PCapabilities(string Version, string Tier, IReadOnlyList<string> Tags, P2PProtocols? Protocols, IReadOnlyList<P2PFeature> Features)
{
    public bool Has(string feature) => Features.Any(f => string.Equals(f.Name, feature, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One entry of <c>v1.peers.list</c>; <see cref="State"/> is <c>disconnected</c>, <c>dialing</c>, <c>connected-lan</c>, <c>connected-wan</c> or <c>relayed</c>.</summary>
public sealed record P2PPeer(string DeviceId, string? Name, string Role, string State, string? RemoteName = null, string? IntroducedBy = null, bool AutoAccept = false)
{
    public bool IsOnline => State.StartsWith("connected", StringComparison.Ordinal) || State == "relayed";

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name! : !string.IsNullOrWhiteSpace(RemoteName) ? RemoteName! : DeviceId.Split('-')[0];
}

/// <summary><c>v1.pair.start</c>: <see cref="Uri"/> for mode <c>invite</c>, <see cref="Code"/> for <c>code</c>.</summary>
public sealed record P2PPairInfo(string SessionId, string Mode, string? Code, string? Uri, DateTime ExpiresAt);

public sealed record P2PSource(string Peer, string? Share, bool Auto, string? State, long Bytes, string? Error);

/// <summary>A transfer in either direction. States: requested, offered, pending, active, waiting, completed, failed, cancelled, rejected.</summary>
public sealed record P2PTransfer
{
    public string Id { get; init; } = "";
    public string Direction { get; init; } = "in";
    public string Peer { get; init; } = "";
    public string Name { get; init; } = "";
    public string State { get; init; } = "";
    public int Files { get; init; }
    public long BytesTotal { get; init; }
    public long BytesDone { get; init; }
    public long BytesReceived { get; init; }
    public long BytesReused { get; init; }
    public string? Directory { get; init; }
    public string? Share { get; init; }
    public IReadOnlyList<P2PSource>? Sources { get; init; }
    public bool AutoSources { get; init; }
    public string? Error { get; init; }
    public DateTime CreatedAt { get; init; }

    public bool IsFinal => State is "completed" or "failed" or "cancelled" or "rejected";

    /// <summary>An incoming transfer waiting for the player's approval.</summary>
    public bool NeedsApproval => Direction == "in" && State == "pending";
}

/// <summary>An entry of the sidecar's <c>shares</c> config: a local path peers may pull.</summary>
public sealed record P2PShareConfig(string Name, string Path, IReadOnlyList<string> Allow, bool AllowAllTrusted = false);

/// <summary>What the launcher keeps about its shares in the config's <c>extensions</c> (the sidecar ignores it).</summary>
public sealed record P2PShareMeta(string Name, string CatalogKey, string Title, string TreeHash, long SizeBytes);

/// <summary><c>v1.services.expose</c>.</summary>
public sealed record P2PServiceExpose(string Name, string Target, IReadOnlyList<string> Protocols, IReadOnlyList<string> Allow, string? Mode = null, bool AllowAllTrusted = false);

public sealed record P2PForward(string Id, string Peer, string Service, string? Listen);

public sealed record P2PBridgeConfig(string Name, int Port, IReadOnlyList<string> Peers);

public sealed record P2POk(bool Ok);

/// <summary>Where the extensions key for the launcher's own data in the sidecar's config lives.</summary>
public static class P2PConfigPaths
{
    public const string LauncherExtensions = "/extensions/app.lapis.launcher";
}

internal static class JsonExtensions
{
    public static T? To<T>(this JsonElement element) => element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? default : element.Deserialize<T>(JsonRpcClient.Json);
}
