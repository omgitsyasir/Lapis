using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Compatibility;
using LANCommander.Launcher.Custom.Developer;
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

    /// <summary>How long a <c>state.sync</c> waits for the launch's achievement fetch before sending what's cached.</summary>
    private static readonly TimeSpan StateSyncFetchWait = TimeSpan.FromSeconds(3);

    /// <summary>The least time between two rescans a run's dropped events trigger.</summary>
    private static readonly TimeSpan DroppedRescanInterval = TimeSpan.FromSeconds(10);

    private readonly IServiceProvider _services;
    private readonly BridgeProfileStore _profiles;
    private readonly LapisUserContext _user;
    private readonly ILogger<BridgeRuntime> _logger;
    private readonly LapisDevTrace? _trace;
    private readonly LiveSessionStore? _live;
    private readonly ConcurrentDictionary<Guid, GameRun> _runs = new();
    private readonly List<IDisposable> _subscriptions = new();
    private Timer? _watchdog;
    private int _started;

    public BridgeRuntime(IServiceProvider services, BridgeProfileStore profiles, LapisUserContext user, ILogger<BridgeRuntime> logger, LapisDevTrace? trace = null, LiveSessionStore? live = null)
    {
        _live = live;
        _services = services;
        _profiles = profiles;
        _user = user;
        _logger = logger;
        _trace = trace;
    }

    /// <summary>Raised when a game's bridges start or stop.</summary>
    public event Action<Guid>? RunsChanged;

    /// <summary>The bridges running for a game, by key, with where each listens.</summary>
    public IReadOnlyDictionary<string, string> GetActiveEndpoints(Guid gameId)
        => _runs.TryGetValue(gameId, out var run)
            ? run.Sessions.ToDictionary(s => s.Key, s => s.Session.Endpoint)
            : new Dictionary<string, string>();

    /// <summary>
    /// A running game's profile and where each of its bridges listens, by key; null when the game runs
    /// no bridges. For the developer status pill.
    /// </summary>
    public (ResolvedBridgeProfile Profile, IReadOnlyDictionary<string, string> Endpoints)? GetRunState(Guid gameId)
        => _runs.TryGetValue(gameId, out var run)
            ? (run.Profile, run.Sessions.ToDictionary(s => s.Key, s => s.Session.Endpoint))
            : null;

    /// <summary>The profile's field mappings with a bridge entry's own merged over them.</summary>
    public static Dictionary<string, string> MappingsFor(BridgeProfileDocument profile, JsonObject settings)
    {
        var mappings = new Dictionary<string, string>(profile.FieldMappings, StringComparer.Ordinal);

        foreach (var (key, value) in BridgeSettingsValidator.ReadStringMap(settings, "fieldMappings") ?? [])
            mappings[key] = value;

        return mappings;
    }

    /// <summary>A bridge entry's own endpoint, else the profile's; placeholders not yet filled.</summary>
    public static string? EndpointFor(BridgeProfileDocument profile, JsonObject settings)
        => settings["endpoint"] is JsonValue endpointValue && endpointValue.TryGetValue<string>(out var own) && !string.IsNullOrWhiteSpace(own)
            ? own
            : profile.EndpointName;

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
        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, _) =>
        {
            _live?.End(e.GameId);
            return StopAsync(e.GameId);
        }));
    }

    /// <summary>The environment variables for a game's process, placeholders filled; empty when it runs no profile.</summary>
    public IReadOnlyDictionary<string, string> GetEnvironment(Guid gameId)
        => _runs.TryGetValue(gameId, out var run) ? run.Environment : new Dictionary<string, string>();

    /// <summary>The named pipes a running game's Wine launch should relay, each with the Unix socket its bridge listens on.</summary>
    public IReadOnlyList<(string PipeName, string SocketPath)> GetPipeRelays(Guid gameId)
        => _runs.TryGetValue(gameId, out var run) ? run.PipeRelays.ToList() : [];

    /// <summary>
    /// Ties <paramref name="resource"/> to the game's run: disposed when the game exits, before its bridges stop.
    /// False when the game has no run (the caller disposes it then).
    /// </summary>
    public bool Attach(Guid gameId, IAsyncDisposable resource)
    {
        if (!_runs.TryGetValue(gameId, out var run))
            return false;

        lock (run.Attachments)
        {
            if (run.IsDisposed)
                return false;

            run.Attachments.Add(resource);
            return true;
        }
    }

    /// <summary>Tests: gives a game a resolved environment without launching it.</summary>
    internal void SetEnvironmentForTest(Guid gameId, IReadOnlyDictionary<string, string> environment)
    {
        var run = new GameRun(new ResolvedBridgeProfile(new BridgeProfileDocument { GameId = gameId }, BridgeProfileSource.None, false));

        foreach (var (name, value) in environment)
            run.Environment[name] = value;

        _runs[gameId] = run;
    }

    /// <summary>Tests: adds a running bridge session to a game's run (creating the run).</summary>
    internal void AddSessionForTest(Guid gameId, string key, IGameBridgeSession session)
        => _runs.GetOrAdd(gameId, id => new GameRun(new ResolvedBridgeProfile(new BridgeProfileDocument { GameId = id }, BridgeProfileSource.None, false)))
            .Sessions.Add((key, session));

    /// <summary>Tests: handles a control message as a running game's bridge would.</summary>
    internal ValueTask HandleControlMessageForTest(Guid gameId, string type, BridgePayload payload)
        => OnControlMessageAsync(gameId,
            _runs.GetOrAdd(gameId, id => new GameRun(new ResolvedBridgeProfile(new BridgeProfileDocument { GameId = id }, BridgeProfileSource.None, false))),
            "test", type, payload);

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
    /// entry's own) field mappings into <paramref name="onUnlocks"/>, and progress reports
    /// (<c>achievement.progress</c>, emulator progress fields) into <paramref name="onProgress"/>.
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
        CancellationToken cancellationToken,
        LapisDevTrace? trace = null,
        Func<IGameBridgeConnection, ValueTask>? onConnected = null,
        Func<string, BridgePayload, ValueTask>? onControlMessage = null,
        Func<IReadOnlyList<BridgeAchievementProgress>, BridgePayload, Task>? onProgress = null)
    {
        var mappings = MappingsFor(profile, settings);
        var endpoint = EndpointFor(profile, settings);

        var context = new GameBridgeContext
        {
            GameId = gameId,
            UserId = userId,
            InstallDirectory = installDirectory,
            Profile = profile,
            Settings = settings,
            Endpoint = endpoint,
            ResolvePlaceholders = placeholders.Resolve,
            OnConnected = onConnected,
            OnPayload = async payload =>
            {
                List<BridgeAchievementUnlock> unlocks;
                List<BridgeAchievementProgress> progress;
                var verbose = trace?.IsVerbose == true;

                if (verbose)
                    trace!.Bridge($"{bridge.Key} received{(payload.IsInitialState ? " initial state" : "")}{(payload.Source != null ? " from " + payload.Source : "")}{(payload.Connection != null ? " from " + payload.Connection.Id : "")}: {LapisDevTrace.Clip(payload.Text)}");

                // session.start, session.end, ping, pong: protocol, not achievements
                if (BridgeMessages.GetControlType(payload.Text) is { } controlType)
                {
                    if (onControlMessage != null)
                        await onControlMessage(controlType, payload);

                    return;
                }

                try
                {
                    unlocks = BridgePayloadMapper.MapAchievementUnlocks(payload.Text, mappings, trace: verbose ? m => trace!.Bridge($"{bridge.Key}: {m}") : null);
                    progress = onProgress != null
                        ? BridgePayloadMapper.MapAchievementProgress(payload.Text, mappings, trace: verbose ? m => trace!.Bridge($"{bridge.Key}: {m}") : null)
                        : [];
                }
                catch (FormatException ex)
                {
                    logger.LogDebug(ex, "Bridge {Bridge} got a payload its mappings can't read", bridge.Key);

                    if (verbose)
                        trace!.Bridge($"{bridge.Key}: parse error, payload skipped ({ex.Message})");

                    return;
                }

                if (verbose)
                    trace!.Bridge($"{bridge.Key}: {unlocks.Count} unlock{(unlocks.Count == 1 ? "" : "s")}"
                        + (progress.Count > 0 ? $", {progress.Count} progress update{(progress.Count == 1 ? "" : "s")}" : "") + " in payload");

                // Progress first: an unlock in the same payload then reads the progress it completes
                if (progress.Count > 0)
                    await onProgress!(progress, payload);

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

        // The overlay's session timer starts now, bridges or not
        _live?.Begin(e.GameId);

        try
        {
            var resolved = await _profiles.ResolveAsync(e.GameId, refresh: true, cancellationToken);

            if (resolved == null)
            {
                _logger.LogDebug("No bridge profile for game {GameId}; it runs without bridges", e.GameId);
                _trace?.Launch($"Game {e.GameId}: no bridge profile (stock server, never reached, no local override); launching without bridges");
                return;
            }

            // Outside Windows a game connects to a Unix socket, never to .NET's emulated named pipe: listen on the
            // socket of the same name. A Windows game under Proton or Wine still opens the pipe inside Wine, so the
            // process starter runs a relay that joins it to the socket.
            var relayPipes = false;

            if (!OperatingSystem.IsWindows() && WineBridgeProfile.UsesNamedPipe(resolved.Profile))
            {
                resolved = resolved with { Profile = WineBridgeProfile.ForPlatform(resolved.Profile, isWindows: false) };

                if (_services.GetService<LapisCompatibility>() is { } compatibility
                    && await compatibility.PredictAsync(e.GameId, e.InstallDirectory, e.Action) is { } wine)
                {
                    relayPipes = true;
                    _trace?.Launch($"Game {e.GameId} runs through {wine.Runner?.Label}: named pipes become Unix sockets, relayed inside Wine");
                }
                else
                {
                    _trace?.Launch($"Game {e.GameId} runs natively: named pipes become Unix sockets of the same name");
                }
            }

            var userId = await _user.GetUserIdAsync();
            var placeholders = new BridgePlaceholders(e.GameId, userId, e.InstallDirectory);
            var plan = PlanBridges(resolved.Profile, out var warnings);

            foreach (var warning in warnings)
                _logger.LogWarning("Game {GameId}: {Warning}", e.GameId, warning);

            var achievements = _services.GetService<AchievementService>();

            var run = new GameRun(resolved);

            // Fetch the schema now, so unlocks during play can be named in toasts even if the server drops,
            // and so the state.sync a connecting game gets is the server's
            if (achievements is { IsAvailable: true })
                run.AchievementsFetch = achievements.GetAsync(e.GameId, refresh: true, CancellationToken.None);

            foreach (var (bridge, settings) in plan)
            {
                try
                {
                    var session = await StartBridgeAsync(bridge, settings, resolved.Profile, placeholders, e.GameId, userId, e.InstallDirectory,
                        (unlocks, payload) => achievements?.ReportUnlocksAsync(e.GameId, unlocks, announce: !payload.IsInitialState) ?? Task.CompletedTask,
                        _logger, cancellationToken, _trace,
                        onConnected: connection => SendStateSyncAsync(e.GameId, run, bridge.Key, connection, "connected"),
                        onControlMessage: (type, payload) => OnControlMessageAsync(e.GameId, run, bridge.Key, type, payload),
                        onProgress: (progress, payload) => achievements?.ReportProgressAsync(e.GameId, progress, announce: !payload.IsInitialState) ?? Task.CompletedTask);

                    if (_trace?.IsVerbose == true)
                        _trace.Bridge($"{bridge.Key} started for game {e.GameId} at {session.Endpoint}");

                    run.Sessions.Add((bridge.Key, session));

                    if (relayPipes && bridge.Key == TransportBridge.KeyFor(BridgeTransportMode.UnixSocket))
                    {
                        var endpoint = EndpointFor(resolved.Profile, settings);

                        run.PipeRelays.Add((placeholders.Resolve(string.IsNullOrWhiteSpace(endpoint) ? WineBridgeProfile.DefaultEndpoint : endpoint.Trim()), session.Endpoint));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Bridge {Bridge} couldn't start for game {GameId}; it's off until the game next launches", bridge.Key, e.GameId);
                    _trace?.Bridge($"{bridge.Key} failed to start: {ex.Message}");
                }
            }

            // {endpoint} is where the profile's transport actually listens, e.g. a free HTTP port
            var transportEndpoint = run.Sessions.FirstOrDefault(s => s.Key == TransportBridge.KeyFor(resolved.Profile.Transport)).Session?.Endpoint ?? "";

            // The game inside Wine opens the pipe, not the socket
            if (run.PipeRelays.FirstOrDefault(r => r.SocketPath == transportEndpoint) is { PipeName: { } relayedPipe })
                transportEndpoint = WineBridgeProfile.PipePath(relayedPipe);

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

            if (_trace?.IsVerbose == true)
                TraceLaunch(e, resolved, placeholders, run, warnings);

            EnsureWatchdog();
            RunsChanged?.Invoke(e.GameId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Game {GameId}'s bridges couldn't be set up; it launches without them", e.GameId);
        }
    }

    /// <summary>
    /// Writes <paramref name="message"/> (one line of JSON) to every game process connected to a duplex
    /// bridge of <paramref name="gameId"/>'s run; returns how many took it. Zero when the game isn't running
    /// or its transport only listens.
    /// </summary>
    public async Task<int> SendToGameAsync(Guid gameId, string message, CancellationToken cancellationToken = default)
    {
        if (!_runs.TryGetValue(gameId, out var run))
            return 0;

        var sent = 0;

        foreach (var (key, session) in run.Sessions)
        {
            if (session is not IDuplexGameBridgeSession duplex)
                continue;

            try
            {
                var count = await duplex.SendAsync(message, cancellationToken);
                sent += count;

                _trace?.Bridge($"{key} sent to {count} client{(count == 1 ? "" : "s")}: {LapisDevTrace.Clip(message)}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Bridge {Bridge} couldn't write to game {GameId}", key, gameId);
            }
        }

        return sent;
    }

    /// <summary>Tells a running game an achievement unlocked (<c>achievement.unlock</c>), for Test Unlock.</summary>
    public Task<int> NotifyAchievementUnlockAsync(Guid gameId, string apiName, CancellationToken cancellationToken = default)
        => SendToGameAsync(gameId, BridgeMessages.CreateAchievementUnlock(apiName), cancellationToken);

    /// <summary>Tells a running game the overlay opened or closed (<c>overlay.state</c>), so it can pause.</summary>
    public Task<int> SendOverlayStateAsync(Guid gameId, bool active, CancellationToken cancellationToken = default)
        => SendToGameAsync(gameId, BridgeMessages.CreateOverlayState(active), cancellationToken);

    /// <summary>Tells a running game which controller is player one (<c>controller.primary</c>).</summary>
    public Task<int> SendPrimaryControllerAsync(Guid gameId, int index, bool isolate, CancellationToken cancellationToken = default)
        => SendToGameAsync(gameId, BridgeMessages.CreateControllerPrimary(index, isolate), cancellationToken);

    /// <summary>Asks a running game to take a screenshot (<c>screenshot.trigger</c>); zero when nothing connected took it.</summary>
    public Task<int> SendTriggerScreenshotAsync(Guid gameId, CancellationToken cancellationToken = default)
        => SendToGameAsync(gameId, BridgeMessages.CreateScreenshotTrigger(), cancellationToken);

    /// <summary>How many game processes are connected to the game's duplex bridges; 0 when it runs none.</summary>
    public int GetConnectedClients(Guid gameId)
        => _runs.TryGetValue(gameId, out var run)
            ? run.Sessions.Sum(s => s.Session is IDuplexGameBridgeSession duplex ? duplex.ConnectedClients : 0)
            : 0;

    /// <summary>A game process connected (or said <c>session.start</c>): sends it the achievements it has.</summary>
    private async ValueTask SendStateSyncAsync(Guid gameId, GameRun run, string bridgeKey, IGameBridgeConnection connection, string reason)
    {
        var state = await GetStateAsync(gameId, run);

        if (state is not var (unlocked, progress))
        {
            _trace?.Bridge($"{bridgeKey}: {connection.Id} {reason}; no achievement list to sync");
            return;
        }

        var sent = await connection.SendAsync(BridgeMessages.CreateStateSync(unlocked, progress));

        _logger.LogDebug("Bridge {Bridge} sent state.sync ({Count} unlocked, {Progress} in progress) to {Client} of game {GameId}: {Result}",
            bridgeKey, unlocked.Count, progress.Count, connection.Id, gameId, sent ? "sent" : "client gone");
        _trace?.Bridge($"{bridgeKey}: {connection.Id} {reason}; state.sync with {unlocked.Count} unlocked, {progress.Count} in progress {(sent ? "sent" : "not sent (client gone)")}");
    }

    private async ValueTask OnControlMessageAsync(Guid gameId, GameRun run, string bridgeKey, string type, BridgePayload payload)
    {
        switch (type)
        {
            case BridgeMessages.SessionStart when payload.Connection != null:
                await SendStateSyncAsync(gameId, run, bridgeKey, payload.Connection, "sent session.start");
                break;

            case BridgeMessages.Ping when payload.Connection != null:
                await payload.Connection.SendAsync(BridgeMessages.CreatePong());
                break;

            case BridgeMessages.SessionEnd:
                _trace?.Bridge($"{bridgeKey}: {payload.Connection?.Id ?? "game"} ended its session");
                RescanIfDropped(gameId, run, bridgeKey, type, payload.Text);
                break;

            case BridgeMessages.BridgeDropped:
                RescanIfDropped(gameId, run, bridgeKey, type, payload.Text);
                break;

            case BridgeMessages.AchievementCleared:
            case BridgeMessages.StatsReset:
                // Lapis keeps unlocks once earned (the server keeps the earliest); a reset in the game doesn't undo them
                _trace?.Bridge($"{bridgeKey}: game sent {type}; Lapis keeps what's already unlocked: {LapisDevTrace.Clip(payload.Text)}");
                break;

            case var telemetry when BridgeMessages.TelemetryTypes.Contains(telemetry):
                var items = BridgePayloadMapper.MapTelemetry(payload.Text);

                if (items.Count > 0)
                    _live?.Apply(gameId, items);
                else
                    _trace?.Bridge($"{bridgeKey}: '{telemetry}' message missing its fields: {LapisDevTrace.Clip(payload.Text)}");

                break;
        }
    }

    /// <summary>
    /// The emulator lost events (<c>bridge.dropped</c>, or <c>session.end</c> with <c>dropped</c>): unlocks among them
    /// never arrived, so read the game's watched files once (<see cref="BridgeScanner"/>), at most once per
    /// <see cref="DroppedRescanInterval"/> per run. Does nothing for a profile with no file watches.
    /// </summary>
    private void RescanIfDropped(Guid gameId, GameRun run, string bridgeKey, string type, string text)
    {
        var dropped = BridgeMessages.GetDroppedCount(type, text);

        if (dropped <= 0)
            return;

        _logger.LogWarning("Game {GameId}'s emulator dropped {Count} bridge events; rescanning its achievement files", gameId, dropped);
        _trace?.Bridge($"{bridgeKey}: emulator dropped {dropped} event{(dropped == 1 ? "" : "s")} ({type})");

        var now = DateTime.UtcNow.Ticks;
        var last = Interlocked.Read(ref run.LastDroppedRescan);

        if (now - last < DroppedRescanInterval.Ticks || Interlocked.CompareExchange(ref run.LastDroppedRescan, now, last) != last)
            return;

        if (_services.GetService<BridgeScanner>() is not { } scanner)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await scanner.ScanAsync(gameId, force: false);
                _trace?.Bridge($"Rescan after dropped events: {result.FilesRead} file(s) read, {result.UnlocksFound} unlock(s) found, {result.Queued} queued");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Rescan after dropped bridge events failed for game {GameId}", gameId);
            }
        });
    }

    /// <summary>
    /// The API names unlocked for the game, and the progress of locked ones that count up: the server's list
    /// (waiting briefly for the launch's fetch), with queued unlocks and local progress.
    /// </summary>
    private async Task<(List<string> Unlocked, Dictionary<string, (int Current, int Max)> Progress)?> GetStateAsync(Guid gameId, GameRun run)
    {
        if (_services.GetService<AchievementService>() is not { } achievements)
            return null;

        try
        {
            if (run.AchievementsFetch is { } fetch)
                await Task.WhenAny(fetch, Task.Delay(StateSyncFetchWait));

            var list = await achievements.GetAsync(gameId, refresh: false);

            if (list == null)
                return null;

            return (list.Achievements.Where(a => a.Unlocked).Select(a => a.ApiName).ToList(),
                list.Achievements
                    .Where(a => !a.Unlocked && a.MaxProgress > 0)
                    .GroupBy(a => a.ApiName, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (g.First().CurrentProgress, g.First().MaxProgress), StringComparer.Ordinal));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't read game {GameId}'s achievements for state.sync", gameId);
            return null;
        }
    }

    /// <summary>The resolved profile, as the game gets it, in the verbose log.</summary>
    private void TraceLaunch(GameBeforeLaunchEvent e, ResolvedBridgeProfile resolved, BridgePlaceholders placeholders, GameRun run, List<string> warnings)
    {
        var profile = resolved.Profile;

        _trace!.Launch($"Game {e.GameId} launching{(e.Action != null ? $" ({e.Action})" : "")} from {e.InstallDirectory}");
        _trace.Launch($"Profile source: {resolved.Source}{(resolved.LocalOverrideApplied ? " + local override" : "")}, schema v{profile.SchemaVersion}");
        _trace.Launch($"Transport: {profile.Transport}, endpoint '{profile.EndpointName}' -> '{placeholders.Resolve(profile.EndpointName ?? "")}'");

        foreach (var (key, endpoint) in run.Sessions.Select(s => (s.Key, s.Session.Endpoint)))
            _trace.Launch($"Bridge {key} listening at {endpoint}");

        foreach (var (name, value) in run.Environment)
            _trace.Launch($"Env {name}={value}");

        if (profile.FieldMappings.Count == 0)
            _trace.Launch("Field mappings: none (built-in formats: JSON events, NDJSON, Goldberg achievements.json, achievements.ini)");

        foreach (var (field, path) in profile.FieldMappings)
            _trace.Launch($"Mapping {field} = {path}");

        foreach (var entry in profile.Bridges)
            _trace.Launch($"Profile entry {entry.Bridge}: {entry.Settings?.ToJsonString() ?? "{}"}");

        foreach (var warning in warnings)
            _trace.Launch($"Warning: {warning}");
    }

    private async Task StopAsync(Guid gameId)
    {
        if (!_runs.TryRemove(gameId, out var run))
            return;

        await run.DisposeAsync();

        _logger.LogInformation("Stopped the bridges for game {GameId}", gameId);
        _trace?.Launch($"Game {gameId} exited; bridges stopped");
        RunsChanged?.Invoke(gameId);

        if (_services.GetService<AchievementService>() is { } achievements)
            _ = achievements.SyncAsync();
    }

    /// <summary>A launch that throws never raises its exit event; stop bridges for games that aren't running.</summary>
    private void EnsureWatchdog()
    {
        if (Volatile.Read(ref _watchdog) != null)
            return;

        var timer = new Timer(_ => CheckRuns(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // Two launches at once: one timer wins, the other is thrown away
        if (Interlocked.CompareExchange(ref _watchdog, timer, null) != null)
        {
            timer.Dispose();
            return;
        }

        timer.Change(WatchdogInterval, WatchdogInterval);
    }

    /// <summary>
    /// The watchdog's tick. Never throws: it runs on a thread-pool timer, where an exception ends the process, and
    /// <see cref="GameClient.IsRunning"/> reads a dictionary the launch thread changes, so it can throw mid-exit.
    /// </summary>
    private void CheckRuns()
    {
        try
        {
            if (_services.GetService<GameClient>() is not { } games)
                return;

            foreach (var (gameId, run) in _runs)
            {
                if (DateTime.UtcNow - run.StartedOn > StartGrace && !GameRunning(games, gameId))
                {
                    _live?.End(gameId);
                    _ = StopAsync(gameId);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Bridge watchdog check failed; trying again at the next tick");
        }
    }

    /// <summary>
    /// <see cref="GameClient.IsRunning"/>, treating a read that races the game's exit as still running: the exit
    /// event or the next tick settles it.
    /// </summary>
    internal static bool GameRunning(GameClient games, Guid gameId)
    {
        try
        {
            return games.IsRunning(gameId);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException)
        {
            return true;
        }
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

        /// <summary>The launch's fetch of the achievement list, which <c>state.sync</c> waits on.</summary>
        public Task<GameAchievementsResponse?>? AchievementsFetch { get; set; }

        public List<(string Key, IGameBridgeSession Session)> Sessions { get; } = new();

        public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

        /// <summary>Named pipes inside Wine to relay to the Unix sockets their bridges listen on.</summary>
        public List<(string PipeName, string SocketPath)> PipeRelays { get; } = new();

        /// <summary>What else lives as long as the run, such as the pipe relays; stopped before the bridges.</summary>
        public List<IAsyncDisposable> Attachments { get; } = new();

        public bool IsDisposed { get; private set; }

        /// <summary>When dropped events last triggered a rescan (UTC ticks), for <see cref="RescanIfDropped"/>.</summary>
        public long LastDroppedRescan;

        public async ValueTask DisposeAsync()
        {
            List<IAsyncDisposable> attachments;

            lock (Attachments)
            {
                IsDisposed = true;
                attachments = Attachments.ToList();
                Attachments.Clear();
            }

            foreach (var attachment in attachments)
            {
                try
                {
                    await attachment.DisposeAsync();
                }
                catch
                {
                    // Already stopping
                }
            }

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
