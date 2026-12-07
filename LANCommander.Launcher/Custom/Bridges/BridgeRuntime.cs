using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.SDK.Services;
using LANCommander.SDK.Plugins;
using LANCommander.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// Runs each launched game's Bridge Profile. On <see cref="GameBeforeLaunchEvent"/> it resolves the
/// profile (server, else cache, plus the local override), starts the profile's transport and any other
/// bridges it lists, and works out the environment the game gets; <see cref="BridgeEnvironmentProcessStarter"/>
/// sets that on the process. On <see cref="GameAfterExitEvent"/> (or once the game is seen to have
/// stopped) the bridges are disposed. Everything fails soft: a bridge that throws is logged and left out,
/// and the game launches regardless.
/// </summary>
public sealed class BridgeRuntime : IDisposable
{
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(2);

    private readonly IServiceProvider _services;
    private readonly BridgeProfileStore _profiles;
    private readonly LapisUserContext _user;
    private readonly ILogger<BridgeRuntime> _logger;
    private readonly ConcurrentDictionary<Guid, GameRun> _runs = new();
    private readonly List<IDisposable> _subscriptions = new();
    private Timer? _watchdog;
    private int _started;

    public BridgeRuntime(IServiceProvider services, BridgeProfileStore profiles, LapisUserContext user, ILogger<BridgeRuntime> logger)
    {
        _services = services;
        _profiles = profiles;
        _user = user;
        _logger = logger;
    }

    /// <summary>Raised when a game's bridges start or stop.</summary>
    public event Action<Guid>? RunsChanged;

    /// <summary>The bridges running for a game, by key, with where each listens.</summary>
    public IReadOnlyDictionary<string, string> GetActiveEndpoints(Guid gameId)
        => _runs.TryGetValue(gameId, out var run)
            ? run.Sessions.ToDictionary(s => s.Key, s => s.Session.Endpoint)
            : new Dictionary<string, string>();

    /// <summary>Subscribes to launch and exit events. Safe to call repeatedly.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        var bus = _services.GetService<IPluginEventBus>();

        if (bus == null)
        {
            _logger.LogWarning("No plugin event bus; game bridges won't run");
            return;
        }

        _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>((e, ct) => OnBeforeLaunchAsync(e, ct)));
        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, _) => StopAsync(e.GameId)));
    }

    /// <summary>The environment variables for a game's process, placeholders filled; empty when it runs no profile.</summary>
    public IReadOnlyDictionary<string, string> GetEnvironment(Guid gameId)
        => _runs.TryGetValue(gameId, out var run) ? run.Environment : new Dictionary<string, string>();

    /// <summary>Tests: gives a game a resolved environment without launching it.</summary>
    internal void SetEnvironmentForTest(Guid gameId, IReadOnlyDictionary<string, string> environment)
    {
        var run = new GameRun(new ResolvedBridgeProfile(new BridgeProfileDocument { GameId = gameId }, BridgeProfileSource.None, false));

        foreach (var (name, value) in environment)
            run.Environment[name] = value;

        _runs[gameId] = run;
    }

    /// <summary>The profile's transport and listed bridges that this launcher knows, in start order.</summary>
    public List<(IGameBridge Bridge, JsonObject Settings)> PlanBridges(BridgeProfileDocument profile, out List<string> warnings)
    {
        warnings = new List<string>();

        var available = _services.GetServices<IGameBridge>()
            .GroupBy(b => b.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

        var plan = new List<(IGameBridge, JsonObject)>();
        var transportKey = TransportBridge.KeyFor(profile.Transport);

        // An entry for the profile's own transport carries its settings rather than starting it twice
        var transportEntry = profile.Bridges.FirstOrDefault(b => b.Bridge == transportKey);

        if (available.TryGetValue(transportKey, out var transport))
            plan.Add((transport, transportEntry?.Settings?.DeepClone().AsObject() ?? new JsonObject()));
        else
            warnings.Add($"No bridge handles the {profile.Transport} transport.");

        foreach (var entry in profile.Bridges.Where(b => b != transportEntry))
        {
            if (!available.TryGetValue(entry.Bridge, out var bridge))
            {
                warnings.Add($"Unknown bridge '{entry.Bridge}' skipped.");
                continue;
            }

            plan.Add((bridge, entry.Settings?.DeepClone().AsObject() ?? new JsonObject()));
        }

        for (var i = plan.Count - 1; i >= 0; i--)
        {
            var (bridge, settings) = plan[i];
            var errors = BridgeSettingsValidator.Validate(bridge.SettingsSchema, settings);

            if (errors.Count == 0)
                continue;

            warnings.Add($"Bridge '{bridge.Key}' skipped: {string.Join(" ", errors)}");
            plan.RemoveAt(i);
        }

        return plan;
    }

    /// <summary>
    /// Starts one bridge for <paramref name="gameId"/>, with payloads mapped through the profile's (and the
    /// entry's own) field mappings into <paramref name="onUnlocks"/>.
    /// </summary>
    public static Task<IGameBridgeSession> StartBridgeAsync(
        IGameBridge bridge,
        JsonObject settings,
        BridgeProfileDocument profile,
        BridgePlaceholders placeholders,
        Guid gameId,
        Guid? userId,
        string? installDirectory,
        Func<IReadOnlyList<BridgeAchievementUnlock>, BridgePayload, Task> onUnlocks,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var mappings = new Dictionary<string, string>(profile.FieldMappings, StringComparer.Ordinal);

        foreach (var (key, value) in BridgeSettingsValidator.ReadStringMap(settings, "fieldMappings") ?? [])
            mappings[key] = value;

        var endpoint = settings["endpoint"] is JsonValue endpointValue && endpointValue.TryGetValue<string>(out var own) && !string.IsNullOrWhiteSpace(own)
            ? own
            : profile.EndpointName;

        var context = new GameBridgeContext
        {
            GameId = gameId,
            UserId = userId,
            InstallDirectory = installDirectory,
            Profile = profile,
            Settings = settings,
            Endpoint = endpoint,
            ResolvePlaceholders = placeholders.Resolve,
            OnPayload = async payload =>
            {
                List<BridgeAchievementUnlock> unlocks;

                try
                {
                    unlocks = BridgePayloadMapper.MapAchievementUnlocks(payload.Text, mappings);
                }
                catch (FormatException ex)
                {
                    logger.LogDebug(ex, "Bridge {Bridge} got a payload its mappings can't read", bridge.Key);
                    return;
                }

                await onUnlocks(unlocks, payload);
            },
        };

        return bridge.StartAsync(context, cancellationToken);
    }

    private async Task OnBeforeLaunchAsync(GameBeforeLaunchEvent e, CancellationToken cancellationToken)
    {
        // A game started twice without exiting keeps its first bridges
        if (_runs.ContainsKey(e.GameId))
            return;

        try
        {
            var resolved = await _profiles.ResolveAsync(e.GameId, refresh: true, cancellationToken);

            if (resolved == null)
            {
                _logger.LogDebug("No bridge profile for game {GameId}; it runs without bridges", e.GameId);
                return;
            }

            var userId = await _user.GetUserIdAsync();
            var placeholders = new BridgePlaceholders(e.GameId, userId, e.InstallDirectory);
            var plan = PlanBridges(resolved.Profile, out var warnings);

            foreach (var warning in warnings)
                _logger.LogWarning("Game {GameId}: {Warning}", e.GameId, warning);

            var achievements = _services.GetService<AchievementService>();

            // Fetch the schema now, so unlocks during play can be named in toasts even if the server drops
            if (achievements is { IsAvailable: true })
                _ = achievements.GetAsync(e.GameId, refresh: true, CancellationToken.None);

            var run = new GameRun(resolved);

            foreach (var (bridge, settings) in plan)
            {
                try
                {
                    var session = await StartBridgeAsync(bridge, settings, resolved.Profile, placeholders, e.GameId, userId, e.InstallDirectory,
                        (unlocks, payload) => achievements?.ReportUnlocksAsync(e.GameId, unlocks, announce: !payload.IsInitialState) ?? Task.CompletedTask,
                        _logger, cancellationToken);

                    run.Sessions.Add((bridge.Key, session));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Bridge {Bridge} couldn't start for game {GameId}; it's off until the game next launches", bridge.Key, e.GameId);
                }
            }

            // {endpoint} is where the profile's transport actually listens, e.g. a free HTTP port
            var transportEndpoint = run.Sessions.FirstOrDefault(s => s.Key == TransportBridge.KeyFor(resolved.Profile.Transport)).Session?.Endpoint ?? "";

            foreach (var (name, template) in resolved.Profile.EnvironmentVariables)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                run.Environment[name] = placeholders.Resolve(template.Replace("{endpoint}", transportEndpoint, StringComparison.OrdinalIgnoreCase));
            }

            if (!_runs.TryAdd(e.GameId, run))
            {
                await run.DisposeAsync();
                return;
            }

            _logger.LogInformation("Game {GameId} runs profile ({Source}{Override}) with {Bridges}; {Count} environment variables",
                e.GameId, resolved.Source, resolved.LocalOverrideApplied ? " + local override" : "",
                run.Sessions.Count == 0 ? "no bridges" : string.Join(", ", run.Sessions.Select(s => $"{s.Key} at {s.Session.Endpoint}")),
                run.Environment.Count);

            EnsureWatchdog();
            RunsChanged?.Invoke(e.GameId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Game {GameId}'s bridges couldn't be set up; it launches without them", e.GameId);
        }
    }

    private async Task StopAsync(Guid gameId)
    {
        if (!_runs.TryRemove(gameId, out var run))
            return;

        await run.DisposeAsync();

        _logger.LogInformation("Stopped the bridges for game {GameId}", gameId);
        RunsChanged?.Invoke(gameId);

        if (_services.GetService<AchievementService>() is { } achievements)
            _ = achievements.SyncAsync();
    }

    /// <summary>A launch that throws never raises its exit event; stop bridges for games that aren't running.</summary>
    private void EnsureWatchdog()
    {
        _watchdog ??= new Timer(_ =>
        {
            GameClient? games;

            try
            {
                games = _services.GetService<GameClient>();
            }
            catch
            {
                return;
            }

            foreach (var (gameId, run) in _runs)
            {
                if (DateTime.UtcNow - run.StartedOn > StartGrace && games != null && !games.IsRunning(gameId))
                    _ = StopAsync(gameId);
            }
        }, null, WatchdogInterval, WatchdogInterval);
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _watchdog?.Dispose();

        foreach (var gameId in _runs.Keys.ToList())
            StopAsync(gameId).GetAwaiter().GetResult();
    }

    private sealed class GameRun(ResolvedBridgeProfile profile) : IAsyncDisposable
    {
        public ResolvedBridgeProfile Profile { get; } = profile;

        public DateTime StartedOn { get; } = DateTime.UtcNow;

        public List<(string Key, IGameBridgeSession Session)> Sessions { get; } = new();

        public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

        public async ValueTask DisposeAsync()
        {
            foreach (var (_, session) in Sessions)
            {
                try
                {
                    await session.DisposeAsync();
                }
                catch
                {
                    // Already stopping; a failed dispose leaves nothing to clean up here
                }
            }
        }
    }
}
