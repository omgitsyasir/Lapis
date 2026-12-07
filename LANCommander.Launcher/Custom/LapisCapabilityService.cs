using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom;

/// <summary>What the connected server is, as far as Lapis features go.</summary>
public enum LapisServerKind
{
    /// <summary>Not probed yet, and nothing cached for this server.</summary>
    Unknown,

    /// <summary>Answers 404 on the capabilities route: a stock LANCommander server. Lapis features stay off.</summary>
    Stock,

    /// <summary>A Lapis server whose contract this launcher speaks.</summary>
    Lapis,

    /// <summary>A Lapis server that no longer answers this launcher's contract version.</summary>
    Incompatible,
}

/// <summary>
/// Probes <c>GET /api/Custom/Capabilities</c> when the launcher connects or a user signs in, and remembers
/// the answer per server address in <see cref="LapisStore"/>, so features keep their last known state
/// offline. Everything Lapis adds asks <see cref="Has"/> before calling the server.
/// </summary>
public sealed class LapisCapabilityService(
    LapisApiClient api,
    LapisStore store,
    IServiceProvider services,
    ILogger<LapisCapabilityService> logger)
{
    private readonly SemaphoreSlim _probeLock = new(1, 1);

    private LapisCapabilities? _capabilities;
    private string? _serverKey;

    public LapisServerKind Kind
    {
        get
        {
            EnsureLoaded();
            return _kind;
        }
        private set => _kind = value;
    }

    private LapisServerKind _kind = LapisServerKind.Unknown;

    public LapisCapabilities? Capabilities => _capabilities;

    /// <summary>The configured server's scheme, host and port, lowercased; what per-server caches are keyed by.</summary>
    public string ServerKey
    {
        get
        {
            EnsureLoaded();
            return _serverKey ?? "";
        }
    }

    /// <summary>Raised, on any thread, after a probe changes what the server offers.</summary>
    public event Action? Changed;

    /// <summary>The server is a compatible Lapis server listing <paramref name="feature"/> (see <see cref="LapisApi.Features"/>).</summary>
    public bool Has(string feature)
    {
        EnsureLoaded();

        return Kind == LapisServerKind.Lapis
            && _capabilities?.Features.Contains(feature, StringComparer.OrdinalIgnoreCase) == true;
    }

    /// <summary>Asks the server again. Returns the kind it turned out to be.</summary>
    public async Task<LapisServerKind> ProbeAsync(CancellationToken cancellationToken = default)
    {
        await _probeLock.WaitAsync(cancellationToken);

        try
        {
            EnsureLoaded();

            var result = await api.GetAsync<LapisCapabilities>(LapisApi.Routes.Capabilities, authenticated: false, cancellationToken);

            if (result.Succeeded)
            {
                var capabilities = result.Data!;
                var kind = capabilities.MinApiVersion > LapisApi.Version
                    ? LapisServerKind.Incompatible
                    : LapisServerKind.Lapis;

                Apply(kind, capabilities);

                logger.LogInformation("Lapis server v{Version} offers {Features}", capabilities.ApiVersion, string.Join(", ", capabilities.Features));
            }
            else if (result.NotSupported)
            {
                Apply(LapisServerKind.Stock, null);
                logger.LogInformation("Connected to a stock LANCommander server; Lapis features are off");
            }
            else
            {
                // Unreachable or failing: keep what's cached for this server
                logger.LogDebug("Lapis capabilities probe got {Status}; keeping {Kind}", result.Status, Kind);
            }

            return Kind;
        }
        finally
        {
            _probeLock.Release();
        }
    }

    private void Apply(LapisServerKind kind, LapisCapabilities? capabilities)
    {
        var changed = kind != Kind
            || !(capabilities?.Features ?? []).SequenceEqual(_capabilities?.Features ?? []);

        Kind = kind;
        _capabilities = capabilities;

        try
        {
            store.Set(CacheKey(_serverKey), JsonSerializer.Serialize(new CachedCapabilities(kind, capabilities), LapisApiClient.Json));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not cache the server's capabilities");
        }

        if (changed)
            Changed?.Invoke();
    }

    /// <summary>Loads the cached answer for the configured server, once per server address.</summary>
    private void EnsureLoaded()
    {
        var serverKey = CurrentServerKey();

        if (serverKey == _serverKey)
            return;

        _serverKey = serverKey;
        Kind = LapisServerKind.Unknown;
        _capabilities = null;

        try
        {
            if (store.Get(CacheKey(serverKey)) is { } json
                && JsonSerializer.Deserialize<CachedCapabilities>(json, LapisApiClient.Json) is { } cached)
            {
                Kind = cached.Kind;
                _capabilities = cached.Capabilities;
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not read the cached capabilities");
        }
    }

    private string CurrentServerKey()
    {
        try
        {
            var address = services.GetService<ISettingsProvider>()?.CurrentValue.Authentication.ServerAddress;

            return address?.GetLeftPart(UriPartial.Authority).ToLowerInvariant() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string CacheKey(string? server) => $"capabilities:{server}";

    private sealed record CachedCapabilities(LapisServerKind Kind, LapisCapabilities? Capabilities);
}
