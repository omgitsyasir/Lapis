using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Bridges;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>Where the profile a game runs under came from.</summary>
public enum BridgeProfileSource
{
    /// <summary>No server profile: a stock server, or a Lapis server never reached. Only a local override runs bridges.</summary>
    None,

    /// <summary>Fetched from the server just now.</summary>
    Server,

    /// <summary>The last profile the server sent, from <see cref="LapisStore"/>.</summary>
    Cache,
}

/// <summary>A profile ready to run, and how it was put together.</summary>
public sealed record ResolvedBridgeProfile(BridgeProfileDocument Profile, BridgeProfileSource Source, bool LocalOverrideApplied);

/// <summary>
/// The player's own changes to the server's profile, set in Settings → Integrations. Applied over every
/// game's profile while <see cref="Enabled"/>.
/// </summary>
public sealed class LocalBridgeOverride
{
    public bool Enabled { get; set; }

    /// <summary>Replaces the server's transport when set.</summary>
    public BridgeTransportMode? Transport { get; set; }

    /// <summary>Replaces the server's endpoint when not empty.</summary>
    public string? EndpointName { get; set; }

    /// <summary>Merged over the server's by key; an empty value removes the server's mapping.</summary>
    public Dictionary<string, string> FieldMappings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Merged over the server's by key; an empty value removes the server's variable.</summary>
    public Dictionary<string, string> EnvironmentVariables { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Fetches Bridge Profiles from the server (feature-detected), caches the last of each per server in
/// <see cref="LapisStore"/> so bridges work offline, and applies the player's <see cref="LocalBridgeOverride"/>.
/// </summary>
public sealed class BridgeProfileStore(
    LapisApiClient api,
    LapisStore store,
    LapisCapabilityService capabilities,
    ILogger<BridgeProfileStore> logger)
{
    /// <summary>How long a launch waits for the server's profile before using the cached one.</summary>
    public static readonly TimeSpan LaunchFetchTimeout = TimeSpan.FromSeconds(3);

    /// <summary>The least time between two page-open refreshes of one game's profile.</summary>
    public static readonly TimeSpan PageRefreshInterval = TimeSpan.FromSeconds(10);

    private const string OverrideKey = "bridge-profile:local-override";

    private readonly ConcurrentDictionary<Guid, DateTime> _pageRefreshes = new();

    /// <summary>Raised after a fetch or an override change.</summary>
    public event Action? Changed;

    /// <summary>
    /// The profile stock Lapis servers start with, mirroring the server's built-in default. Used only
    /// under a local override when the server never sent one.
    /// </summary>
    public static BridgeProfileDocument BuiltInDefault() => new()
    {
        Transport = OperatingSystem.IsWindows() ? BridgeTransportMode.NamedPipe : BridgeTransportMode.UnixSocket,
        EndpointName = "lapis-bridge-{gameId}",
        EnvironmentVariables = new(StringComparer.Ordinal)
        {
            ["LAPIS_BRIDGE_ENDPOINT"] = "lapis-bridge-{gameId}",
            ["LAPIS_GAME_ID"] = "{gameId}",
        },
    };

    public BridgeProfileDocument? GetCachedDefault() => Read(CacheKey(null));

    public BridgeProfileDocument? GetCachedForGame(Guid gameId) => Read(CacheKey(gameId));

    /// <summary>Fetches the server's default profile. Returns null, keeping the cache, when it can't.</summary>
    public Task<BridgeProfileDocument?> RefreshDefaultAsync(CancellationToken cancellationToken = default)
        => FetchAsync(null, cancellationToken);

    /// <summary>Fetches a game's profile (merged over the default by the server). Returns null, keeping the cache, when it can't.</summary>
    public Task<BridgeProfileDocument?> RefreshForGameAsync(Guid gameId, CancellationToken cancellationToken = default)
        => FetchAsync(gameId, cancellationToken);

    /// <summary>
    /// Fetches a game's profile in the background when its page opens (online only, at most once per
    /// <see cref="PageRefreshInterval"/>), so a change made on the server shows without launching the game.
    /// <see cref="Changed"/> is raised when it arrives.
    /// </summary>
    public void RefreshForGameInBackground(Guid gameId)
    {
        if (gameId == Guid.Empty || !api.IsOnline)
            return;

        var now = DateTime.UtcNow;

        if (_pageRefreshes.TryGetValue(gameId, out var last) && now - last < PageRefreshInterval)
            return;

        _pageRefreshes[gameId] = now;

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshForGameAsync(gameId);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Refreshing game {GameId}'s bridge profile failed", gameId);
            }
        });
    }

    /// <summary>
    /// The profile a game runs under: the server's (fetched now when <paramref name="refresh"/>, waiting at
    /// most <see cref="LaunchFetchTimeout"/>), else the cached one for the game, else the cached default,
    /// with the local override on top. Null when there's nothing to run: no server profile and no override.
    /// </summary>
    public async Task<ResolvedBridgeProfile?> ResolveAsync(Guid gameId, bool refresh, CancellationToken cancellationToken = default)
    {
        BridgeProfileDocument? profile = null;
        var source = BridgeProfileSource.None;

        if (refresh)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LaunchFetchTimeout);

            try
            {
                profile = await RefreshForGameAsync(gameId, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogDebug("The server took too long to send game {GameId}'s bridge profile; using the cache", gameId);
            }

            if (profile != null)
                source = BridgeProfileSource.Server;
        }

        if (profile == null)
        {
            profile = GetCachedForGame(gameId);

            if (profile == null && GetCachedDefault() is { } defaults)
            {
                profile = defaults;
                profile.GameId = gameId;
            }

            if (profile != null)
                source = BridgeProfileSource.Cache;
        }

        var localOverride = GetOverride();

        if (profile == null && !localOverride.Enabled)
            return null;

        profile ??= BuiltInDefault();
        profile.GameId = gameId;

        if (localOverride.Enabled)
            profile = ApplyOverride(profile, localOverride);

        return new ResolvedBridgeProfile(profile, source, localOverride.Enabled);
    }

    public LocalBridgeOverride GetOverride()
    {
        try
        {
            if (store.Get(OverrideKey) is { } json)
                return JsonSerializer.Deserialize<LocalBridgeOverride>(json, LapisApiClient.Json) ?? new();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The local bridge override couldn't be read; ignoring it");
        }

        return new LocalBridgeOverride();
    }

    public void SaveOverride(LocalBridgeOverride localOverride)
    {
        store.Set(OverrideKey, JsonSerializer.Serialize(localOverride, LapisApiClient.Json));
        Changed?.Invoke();
    }

    /// <summary><paramref name="localOverride"/> over a copy of <paramref name="profile"/>.</summary>
    public static BridgeProfileDocument ApplyOverride(BridgeProfileDocument profile, LocalBridgeOverride localOverride)
    {
        var merged = Clone(profile);

        if (localOverride.Transport is { } transport)
            merged.Transport = transport;

        if (!string.IsNullOrWhiteSpace(localOverride.EndpointName))
            merged.EndpointName = localOverride.EndpointName.Trim();

        MergeMap(merged.FieldMappings, localOverride.FieldMappings);
        MergeMap(merged.EnvironmentVariables, localOverride.EnvironmentVariables);

        return merged;
    }

    public static BridgeProfileDocument Clone(BridgeProfileDocument profile)
    {
        var copy = JsonSerializer.Deserialize<BridgeProfileDocument>(JsonSerializer.Serialize(profile, LapisApiClient.Json), LapisApiClient.Json)!;

        // Deserializing replaces the ordinal dictionaries with default ones
        copy.FieldMappings = new(copy.FieldMappings ?? [], StringComparer.Ordinal);
        copy.EnvironmentVariables = new(copy.EnvironmentVariables ?? [], StringComparer.Ordinal);
        copy.Bridges ??= [];

        return copy;
    }

    private static void MergeMap(Dictionary<string, string> target, Dictionary<string, string>? changes)
    {
        foreach (var (key, value) in changes ?? [])
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            if (string.IsNullOrEmpty(value))
                target.Remove(key.Trim());
            else
                target[key.Trim()] = value;
        }
    }

    private async Task<BridgeProfileDocument?> FetchAsync(Guid? gameId, CancellationToken cancellationToken)
    {
        if (!api.IsOnline)
            return null;

        if (capabilities.Kind == LapisServerKind.Unknown)
            await capabilities.ProbeAsync(cancellationToken);

        if (!capabilities.Has(LapisApi.Features.BridgeProfiles))
            return null;

        var route = gameId.HasValue
            ? $"{LapisApi.Routes.BridgeProfile}?gameId={gameId.Value}"
            : LapisApi.Routes.BridgeProfile;

        var result = await api.GetAsync<BridgeProfileDocument>(route, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            logger.LogDebug("Could not fetch the bridge profile for {Game}: {Status}", gameId?.ToString() ?? "the server default", result.Status);
            return null;
        }

        var profile = Clone(result.Data!);

        if (profile.SchemaVersion > BridgeProfileDocument.CurrentSchemaVersion)
            logger.LogWarning("The server sent bridge profile schema v{Version}; this launcher reads v{Supported} and may miss settings",
                profile.SchemaVersion, BridgeProfileDocument.CurrentSchemaVersion);

        Write(CacheKey(gameId), profile);
        Changed?.Invoke();

        return Clone(profile);
    }

    private BridgeProfileDocument? Read(string key)
    {
        try
        {
            return store.Get(key) is { } json
                ? Clone(JsonSerializer.Deserialize<BridgeProfileDocument>(json, LapisApiClient.Json)!)
                : null;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Ignoring an unreadable cached bridge profile ({Key})", key);
            return null;
        }
    }

    private void Write(string key, BridgeProfileDocument profile)
    {
        try
        {
            store.Set(key, JsonSerializer.Serialize(profile, LapisApiClient.Json));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not cache the bridge profile ({Key})", key);
        }
    }

    private string CacheKey(Guid? gameId) => $"bridge-profile:{capabilities.ServerKey}:{gameId?.ToString() ?? "default"}";
}
