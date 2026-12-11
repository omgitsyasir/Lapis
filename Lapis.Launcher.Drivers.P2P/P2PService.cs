using System.Collections.Concurrent;
using System.Text.Json;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>Free space on the volume a folder is on (a port, so offer approval is testable).</summary>
public interface IDiskSpace
{
    /// <summary>Bytes free where <paramref name="path"/> is (or would be created); null when unknown.</summary>
    long? FreeBytes(string path);
}

public sealed class DriveDiskSpace : IDiskSpace
{
    public long? FreeBytes(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public sealed record P2PServiceOptions
{
    /// <summary>Where base views of overlaid games are built.</summary>
    public string ViewsDirectory { get; init; } = "";

    /// <summary>Spare room an approved offer needs beyond its size (the larger of 5% and this).</summary>
    public long MinimumSpareBytes { get; init; } = 64L * 1024 * 1024;
}

/// <summary>
/// <see cref="IP2PService"/> over the sidecar: peers (role badges), pairing links, shares keyed on tree hashes and
/// incoming offers. Roles are the sidecar's to enforce; this never asks for more than the player chose, and a
/// peer joins as <c>restricted</c> until pairing completes and the player's chosen role is applied.
/// </summary>
public sealed class P2PService : IP2PService, IDisposable
{
    private readonly P2PDaemon _daemon;
    private readonly IDiskSpace _disk;
    private readonly P2PServiceOptions _options;
    private readonly ILogger<P2PService>? _logger;
    private readonly ConcurrentDictionary<string, PeerRole> _pendingRoles = new();
    private readonly SemaphoreSlim _config = new(1, 1);

    public P2PService(P2PDaemon daemon, IDiskSpace? disk = null, P2PServiceOptions? options = null, ILogger<P2PService>? logger = null)
    {
        _daemon = daemon;
        _disk = disk ?? new DriveDiskSpace();
        _options = options ?? new P2PServiceOptions();
        _logger = logger;
        daemon.StatusChanged += OnStatusChanged;
        daemon.EventReceived += OnEvent;
    }

    public P2PStatus Status => _daemon.Status;

    public string? DeviceId => _daemon.DeviceId;

    public event EventHandler? StatusChanged;

    public event EventHandler? PeersChanged;

    public event EventHandler? OffersChanged;

    private void OnStatusChanged(object? sender, EventArgs e) => StatusChanged?.Invoke(this, EventArgs.Empty);

    private void OnEvent(P2PEvent e)
    {
        switch (e.Type)
        {
            case "pair.succeeded":
                // The new peer is restricted; the role the player picked for the invite is applied now
                if (e.String("sessionId") is { } session && e.String("deviceId") is { } device && _pendingRoles.TryRemove(session, out var role) && role != PeerRole.Restricted)
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await SetRoleAsync(device, role);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogWarning(ex, "[P2P] The role of a newly paired peer couldn't be set");
                        }
                    });

                PeersChanged?.Invoke(this, EventArgs.Empty);
                break;

            case "pair.failed":
                if (e.String("sessionId") is { } failed)
                    _pendingRoles.TryRemove(failed, out _);
                break;

            case "peer.connected" or "peer.disconnected" or "peer.introduced" or "peer.unintroduced":
                PeersChanged?.Invoke(this, EventArgs.Empty);
                break;

            case "transfer.offered" or "transfer.completed" or "transfer.failed" or "transfer.accepted":
                OffersChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    public async Task<IReadOnlyList<PeerInfo>> ListPeersAsync(CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return [];

        try
        {
            return (await client.PeersAsync(cancellationToken)).Select(ToPeerInfo).ToList();
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogDebug(ex, "[P2P] Peers couldn't be listed");
            return [];
        }
    }

    public static PeerInfo ToPeerInfo(P2PPeer peer) => new(peer.DeviceId, peer.DisplayName, ParseRole(peer.Role), peer.IsOnline);

    public static PeerRole ParseRole(string? role) => role?.ToLowerInvariant() switch
    {
        "admin" => PeerRole.Admin,
        "full" => PeerRole.Full,
        _ => PeerRole.Restricted,
    };

    public static string RoleName(PeerRole role) => role.ToString().ToLowerInvariant();

    public async Task<string?> CreatePairingLinkAsync(PeerRole role, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return null;

        try
        {
            var info = await client.PairStartAsync("invite", 600, cancellationToken);

            if (info?.Uri is not { Length: > 0 } uri)
                return null;

            if (role != PeerRole.Restricted)
                _pendingRoles[info.SessionId] = role;

            return uri;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogWarning(ex, "[P2P] A pairing link couldn't be made");
            return null;
        }
    }

    public async Task<PeerInfo?> AcceptPairingAsync(string link, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client || string.IsNullOrWhiteSpace(link))
            return null;

        try
        {
            var peer = await client.PairAcceptAsync(link.Trim(), null, cancellationToken);
            PeersChanged?.Invoke(this, EventArgs.Empty);
            return peer == null ? null : ToPeerInfo(peer);
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogWarning(ex, "[P2P] Pairing failed");
            return null;
        }
    }

    public async Task<bool> SetRoleAsync(string peerId, PeerRole role, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return false;

        try
        {
            await client.PeerSetRoleAsync(peerId, RoleName(role), cancellationToken);
            PeersChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogWarning(ex, "[P2P] A role couldn't be set");
            return false;
        }
    }

    // ----- Shares -----

    public async Task<IReadOnlyList<GameShare>> ListSharesAsync(string? peerId = null, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return [];

        try
        {
            var (configs, metas) = await ReadSharesAsync(client, cancellationToken);

            return metas
                .Select(m => (Meta: m, Config: configs.FirstOrDefault(c => c.Name == m.Name)))
                .Where(x => x.Config != null && (peerId == null || x.Config.AllowAllTrusted || x.Config.Allow.Contains(peerId)))
                .Select(x => new GameShare(x.Meta.Name, x.Meta.CatalogKey, x.Meta.Title, x.Meta.TreeHash, x.Meta.SizeBytes, x.Config!.Allow))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException or JsonException)
        {
            _logger?.LogWarning(ex, "[P2P] Shares couldn't be read");
            return [];
        }
    }

    public async Task<GameShare?> ShareGameAsync(ShareGameRequest request, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client || P2PNames.ShareFor(request.TreeHash) is not { } name || !Directory.Exists(request.InstallDirectory))
            return null;

        await _config.WaitAsync(cancellationToken);

        try
        {
            var views = string.IsNullOrEmpty(_options.ViewsDirectory) ? Path.Combine(Path.GetTempPath(), "LapisP2PViews") : _options.ViewsDirectory;
            var path = BaseViewBuilder.Prepare(request.InstallDirectory, Path.Combine(views, name));

            var (configs, metas) = await ReadSharesAsync(client, cancellationToken);
            var share = new P2PShareConfig(name, path, request.PeerIds.Distinct().ToList());
            configs = configs.Where(c => c.Name != name).Append(share).ToList();
            metas = metas.Where(m => m.Name != name).Append(new P2PShareMeta(name, request.Key.ToString(), request.Title, request.TreeHash, request.SizeBytes)).ToList();

            await client.ConfigSetAsync("shares", configs.Select(c => new { name = c.Name, path = c.Path, allow = c.Allow, allowAllTrusted = c.AllowAllTrusted }), cancellationToken);
            await client.ConfigSetAsync(P2PConfigPaths.LauncherExtensions, new { shares = metas }, cancellationToken);

            return new GameShare(name, request.Key.ToString(), request.Title, request.TreeHash, request.SizeBytes, share.Allow);
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "[P2P] {Title} couldn't be shared", request.Title);
            return null;
        }
        finally
        {
            _config.Release();
        }
    }

    public async Task<bool> UnshareGameAsync(string shareId, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return false;

        await _config.WaitAsync(cancellationToken);

        try
        {
            var (configs, metas) = await ReadSharesAsync(client, cancellationToken);

            if (configs.All(c => c.Name != shareId))
                return false;

            await client.ConfigSetAsync("shares", configs.Where(c => c.Name != shareId).Select(c => new { name = c.Name, path = c.Path, allow = c.Allow, allowAllTrusted = c.AllowAllTrusted }), cancellationToken);
            await client.ConfigSetAsync(P2PConfigPaths.LauncherExtensions, new { shares = metas.Where(m => m.Name != shareId) }, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogWarning(ex, "[P2P] A share couldn't be removed");
            return false;
        }
        finally
        {
            _config.Release();
        }
    }

    private static async Task<(List<P2PShareConfig> Configs, List<P2PShareMeta> Metas)> ReadSharesAsync(P2PClient client, CancellationToken ct)
    {
        var configs = new List<P2PShareConfig>();
        var shares = await client.ConfigGetAsync("shares", ct);

        if (shares.ValueKind == JsonValueKind.Array)
            foreach (var item in shares.EnumerateArray())
                configs.Add(new P2PShareConfig(
                    item.GetProperty("name").GetString() ?? "",
                    item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                    item.TryGetProperty("allow", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [],
                    item.TryGetProperty("allowAllTrusted", out var all) && all.ValueKind == JsonValueKind.True));

        var metas = new List<P2PShareMeta>();

        try
        {
            var ext = await client.ConfigGetAsync(P2PConfigPaths.LauncherExtensions, ct);

            if (ext.ValueKind == JsonValueKind.Object && ext.TryGetProperty("shares", out var list) && list.ValueKind == JsonValueKind.Array)
                metas = list.EnumerateArray().Select(m => m.Deserialize<P2PShareMeta>(JsonRpcClient.Json)).Where(m => m != null).Select(m => m!).ToList();
        }
        catch (P2PRpcException)
        {
            // No launcher data yet
        }

        return (configs, metas);
    }

    // ----- Offers -----

    public async Task<IReadOnlyList<TransferOffer>> ListOffersAsync(CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return [];

        try
        {
            return (await client.TransfersAsync(cancellationToken))
                .Where(t => t.NeedsApproval)
                .Select(t => new TransferOffer(t.Id, t.Peer, "", t.Name, "", t.BytesTotal, t.CreatedAt))
                .OrderByDescending(o => o.OfferedOn)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogDebug(ex, "[P2P] Offers couldn't be listed");
            return [];
        }
    }

    /// <summary>The room an offer of <paramref name="sizeBytes"/> needs.</summary>
    public long RequiredSpace(long sizeBytes) => sizeBytes + Math.Max(sizeBytes / 20, _options.MinimumSpareBytes);

    public async Task<OfferResult> RespondToOfferAsync(string offerId, bool accept, string? destination, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return new(false, "P2P isn't running.");

        try
        {
            var offer = (await client.TransfersAsync(cancellationToken)).FirstOrDefault(t => t.Id == offerId && t.NeedsApproval);

            if (offer == null)
                return new(false, "That offer is no longer open.");

            if (!accept)
            {
                await client.TransferRejectAsync(offerId, cancellationToken);
                OffersChanged?.Invoke(this, EventArgs.Empty);
                return OfferResult.Success;
            }

            if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination))
                return new(false, "Choose a folder to receive it into.");

            var need = RequiredSpace(offer.BytesTotal);

            if (_disk.FreeBytes(destination) is { } free && free < need)
                return new(false, $"Not enough free space: {Format(need)} needed, {Format(free)} available.");

            await client.TransferApproveAsync(offerId, destination, cancellationToken);
            OffersChanged?.Invoke(this, EventArgs.Empty);
            return OfferResult.Success;
        }
        catch (Exception ex) when (ex is IOException or P2PRpcException)
        {
            _logger?.LogWarning(ex, "[P2P] An offer couldn't be answered");
            return new(false, ex.Message);
        }
    }

    internal static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }

    /// <summary>Runs <paramref name="action"/> with the sidecar's config to itself: its config is read-modify-write, so shares, bridges and saves all go through here.</summary>
    internal async Task<T?> WithConfigAsync<T>(Func<P2PClient, Task<T>> action, CancellationToken cancellationToken = default)
    {
        if (_daemon.Client is not { } client)
            return default;

        await _config.WaitAsync(cancellationToken);

        try
        {
            return await action(client);
        }
        finally
        {
            _config.Release();
        }
    }

    /// <summary>Adds or replaces a share (by name) in the sidecar's config.</summary>
    internal Task<bool> UpsertShareAsync(P2PShareConfig share, CancellationToken cancellationToken = default)
        => WithConfigAsync(async client =>
        {
            var (configs, _) = await ReadSharesAsync(client, cancellationToken);
            configs = configs.Where(c => c.Name != share.Name).Append(share).ToList();
            await client.ConfigSetAsync("shares", configs.Select(c => new { name = c.Name, path = c.Path, allow = c.Allow, allowAllTrusted = c.AllowAllTrusted }), cancellationToken);
            return true;
        }, cancellationToken);

    public void Dispose()
    {
        _daemon.StatusChanged -= OnStatusChanged;
        _daemon.EventReceived -= OnEvent;
        _config.Dispose();
    }
}
