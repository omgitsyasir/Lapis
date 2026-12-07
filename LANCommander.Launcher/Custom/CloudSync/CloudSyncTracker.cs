using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.SDK.Clients;
using LANCommander.SDK.Plugins;
using LANCommander.SDK.Plugins.Events;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.CloudSync;

/// <summary>
/// Per-game cloud save state. <c>GameClient.RunAsync</c> syncs saves silently, so this pieces the state
/// together from what can be observed without touching the SDK:
/// <list type="bullet">
/// <item>the play button (<see cref="BeginLaunch"/> / <see cref="EndLaunchAttempt"/>) and
/// <see cref="GameBeforeLaunchEvent"/> bracket the pre-launch save download,</item>
/// <item>the game leaving <c>GameClient.IsRunning</c> and <see cref="GameAfterExitEvent"/> bracket the
/// post-exit upload,</item>
/// <item><see cref="SaveTransferObserverHandler"/> reports each save request and whether it worked.</item>
/// </list>
/// </summary>
public sealed class CloudSyncTracker : IDisposable
{
    // A launch that throws never raises its closing event, so a window can't stay open forever
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromMilliseconds(500);

    private enum Phase
    {
        Idle,
        PreLaunch,
        Running,
        PostExit,
    }

    private sealed class GameState
    {
        public Phase Phase;
        public DateTime PhaseSince;
        public int InFlight;
        public bool DownloadFailed;
        public bool UploadFailed;
    }

    private readonly IServiceProvider _services;
    private readonly ILogger<CloudSyncTracker> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, GameState> _games = new();
    private readonly List<IDisposable> _subscriptions = new();

    private Timer? _exitPoll;
    private IConnectionClient? _connection;
    private int _started;

    /// <summary>Raised, on any thread, with the id of a game whose status may have changed; <see cref="Guid.Empty"/> for all games.</summary>
    public event Action<Guid>? StatusChanged;

    // Only the service provider is taken here: this is built while the HttpClient pipeline is, and the
    // SDK clients that need that HttpClient can't be resolved from inside it.
    public CloudSyncTracker(IServiceProvider services, ILogger<CloudSyncTracker> logger)
    {
        _services = services;
        _logger = logger;

        // Subscribe once the pipeline that built us is done
        _ = Task.Run(EnsureStarted);
    }

    /// <summary>Hooks up the plugin events and connection events. Safe to call repeatedly.</summary>
    public void EnsureStarted()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        try
        {
            var bus = _services.GetService<IPluginEventBus>();

            if (bus != null)
            {
                _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>((e, _) => { OnLaunched(e.GameId); return Task.CompletedTask; }));
                _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, _) => { OnAfterExit(e.GameId); return Task.CompletedTask; }));
            }

            _connection = _services.GetService<IConnectionClient>();

            if (_connection != null)
            {
                _connection.OnConnect += OnConnectionChanged;
                _connection.OnDisconnect += OnConnectionChanged;
                _connection.OnOfflineModeEnabled += OnConnectionChanged;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cloud save status could not follow launches");
        }
    }

    public CloudSyncStatus GetStatus(Guid gameId)
    {
        if (!IsConnected())
            return CloudSyncStatus.Offline;

        lock (_gate)
        {
            if (!_games.TryGetValue(gameId, out var state))
                return CloudSyncStatus.UpToDate;

            ExpireWindow(state);

            if (state.InFlight > 0 || state.Phase is Phase.PreLaunch or Phase.PostExit)
                return CloudSyncStatus.Syncing;

            return state.DownloadFailed || state.UploadFailed
                ? CloudSyncStatus.Error
                : CloudSyncStatus.UpToDate;
        }
    }

    /// <summary>The game's process has been started and hasn't been seen to exit.</summary>
    public bool IsLaunched(Guid gameId)
    {
        lock (_gate)
            return _games.TryGetValue(gameId, out var state) && state.Phase == Phase.Running;
    }

    /// <summary>The play button was pressed: the SDK pulls the latest save before the game starts.</summary>
    public void BeginLaunch(Guid gameId)
    {
        lock (_gate)
        {
            var state = Get(gameId);

            if (state.Phase is Phase.Running)
                return;

            SetPhase(state, Phase.PreLaunch);
        }

        Raise(gameId);
    }

    /// <summary>The play button finished: a launch that never got as far as starting the game ends here.</summary>
    public void EndLaunchAttempt(Guid gameId)
    {
        lock (_gate)
        {
            if (!_games.TryGetValue(gameId, out var state) || state.Phase != Phase.PreLaunch)
                return;

            SetPhase(state, Phase.Idle);
        }

        Raise(gameId);
    }

    internal void TransferStarted(SaveTransfer transfer)
    {
        Guid gameId;

        lock (_gate)
        {
            if (!TryAttribute(transfer, out gameId))
                return;

            Get(gameId).InFlight++;
        }

        Raise(gameId);
    }

    /// <param name="succeeded">Null when the request was cancelled, which says nothing either way.</param>
    internal void TransferCompleted(SaveTransfer transfer, bool? succeeded)
    {
        Guid gameId;

        lock (_gate)
        {
            if (!TryAttribute(transfer, out gameId))
                return;

            var state = Get(gameId);
            state.InFlight = Math.Max(0, state.InFlight - 1);

            if (succeeded.HasValue)
            {
                // Retries run in a loop: the last attempt's result is the one that counts
                if (transfer.Kind == SaveTransferKind.Upload)
                    state.UploadFailed = !succeeded.Value;
                else
                    state.DownloadFailed = !succeeded.Value;
            }
        }

        if (succeeded == false)
            _logger.LogDebug("Save {Kind} failed for game {GameId}", transfer.Kind, gameId);

        Raise(gameId);
    }

    private void OnLaunched(Guid gameId)
    {
        lock (_gate)
        {
            SetPhase(Get(gameId), Phase.Running);
            _exitPoll ??= new Timer(_ => PollForExit(), null, ExitPollInterval, ExitPollInterval);
        }

        Raise(gameId);
    }

    private void OnAfterExit(Guid gameId)
    {
        lock (_gate)
        {
            if (_games.TryGetValue(gameId, out var state))
                SetPhase(state, Phase.Idle);

            StopPollIfIdle();
        }

        Raise(gameId);
    }

    /// <summary>The SDK uploads saves as soon as the process exits; that's when the post-exit window opens.</summary>
    private void PollForExit()
    {
        GameClient? gameClient;

        try
        {
            gameClient = _services.GetService<GameClient>();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not resolve GameClient to follow running games");
            return;
        }

        if (gameClient == null)
            return;

        var exited = new List<Guid>();

        lock (_gate)
        {
            foreach (var (gameId, state) in _games.Where(g => g.Value.Phase == Phase.Running))
            {
                if (gameClient.IsRunning(gameId))
                    continue;

                SetPhase(state, Phase.PostExit);
                exited.Add(gameId);
            }

            StopPollIfIdle();
        }

        foreach (var gameId in exited)
            Raise(gameId);
    }

    private void OnConnectionChanged(object? sender, EventArgs e) => Raise(Guid.Empty);

    private bool IsConnected()
    {
        try
        {
            var connection = _connection ?? _services.GetService<IConnectionClient>();

            return connection != null && !connection.IsOfflineMode() && connection.IsConnected();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Requests by save id carry no game; they belong to whichever game is mid-sync, if it's only one.</summary>
    private bool TryAttribute(SaveTransfer transfer, out Guid gameId)
    {
        if (transfer.GameId is { } id)
        {
            gameId = id;
            return true;
        }

        var syncing = _games.Where(g => g.Value.Phase is Phase.PreLaunch or Phase.PostExit).Take(2).ToList();

        gameId = syncing.Count == 1 ? syncing[0].Key : Guid.Empty;
        return syncing.Count == 1;
    }

    private GameState Get(Guid gameId)
    {
        if (!_games.TryGetValue(gameId, out var state))
            _games[gameId] = state = new GameState();

        return state;
    }

    private static void SetPhase(GameState state, Phase phase)
    {
        state.Phase = phase;
        state.PhaseSince = DateTime.UtcNow;
    }

    private static void ExpireWindow(GameState state)
    {
        if (state.Phase is Phase.PreLaunch or Phase.PostExit && DateTime.UtcNow - state.PhaseSince > WindowTimeout)
            SetPhase(state, Phase.Idle);
    }

    private void StopPollIfIdle()
    {
        if (_exitPoll == null || _games.Values.Any(s => s.Phase == Phase.Running))
            return;

        _exitPoll.Dispose();
        _exitPoll = null;
    }

    private void Raise(Guid gameId)
    {
        try
        {
            StatusChanged?.Invoke(gameId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A cloud status listener failed");
        }
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        if (_connection != null)
        {
            _connection.OnConnect -= OnConnectionChanged;
            _connection.OnDisconnect -= OnConnectionChanged;
            _connection.OnOfflineModeEnabled -= OnConnectionChanged;
        }

        _exitPoll?.Dispose();
    }
}
