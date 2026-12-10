using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Custom.TreeHash;
using Lapis.SDK.Services;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// Computes the <c>lapis-tree-v1</c> hash of each base layer that has none (new, or cleared because its folder or
/// version changed), in the background: a while after it's asked (<see cref="StartDelay"/>), one game at a time,
/// never while a game runs (a launch cancels the hash under way; it's taken up again after the game exits).
/// Writes nothing into game folders. A folder whose hash fails isn't tried again until the launcher restarts.
/// </summary>
public sealed class TreeHashQueue(
    GameRecordStore store,
    TreeHashService hasher,
    IServiceProvider services,
    ILogger<TreeHashQueue> logger) : IDisposable
{
    /// <summary>How long after being asked the queue starts, so startup and syncs settle first.</summary>
    internal TimeSpan StartDelay { get; set; } = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly HashSet<Guid> _running = new();
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _subscriptions = new();
    private readonly CancellationTokenSource _stopping = new();
    private CancellationTokenSource? _current;
    private Task? _loop;
    private bool _again;
    private int _started;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1 || services.GetService<IPluginEventBus>() is not { } bus)
            return;

        _subscriptions.Add(bus.Subscribe<GameBeforeLaunchEvent>((e, _) =>
        {
            lock (_gate)
            {
                _running.Add(e.GameId);
                _current?.Cancel();
            }

            return Task.CompletedTask;
        }));

        _subscriptions.Add(bus.Subscribe<GameAfterExitEvent>((e, _) =>
        {
            lock (_gate)
                _running.Remove(e.GameId);

            Kick();
            return Task.CompletedTask;
        }));
    }

    /// <summary>Starts the queue (after <see cref="StartDelay"/>), or has it look again when it's already going.</summary>
    public void Kick()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false })
            {
                _again = true;
                return;
            }

            _loop = Task.Run(() => LoopAsync(_stopping.Token));
        }
    }

    /// <summary>Hashes every base layer that needs it now, with no delay. Returns how many were recorded.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var hashed = 0;

        while (await NextAsync(cancellationToken) is { } next)
        {
            if (await HashAsync(next.RecordId, next.RootPath, cancellationToken))
                hashed++;
        }

        return hashed;
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        try
        {
            do
            {
                lock (_gate)
                    _again = false;

                await Task.Delay(StartDelay, stopping);

                if (AnyGameRunning())
                    return; // Taken up again after the game exits

                await RunOnceAsync(stopping);
            }
            while (Again());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Library] Tree hashing stopped");
        }

        bool Again()
        {
            lock (_gate)
                return _again;
        }
    }

    private async Task<(Guid RecordId, string RootPath)?> NextAsync(CancellationToken cancellationToken)
    {
        if (AnyGameRunning())
            return null;

        foreach (var record in await store.ListAsync(cancellationToken))
        {
            if (record.BaseLayer is { TreeHash: null, RootPath: { } root }
                && !_failed.Contains(root)
                && Directory.Exists(root))
                return (record.Id, root);
        }

        return null;
    }

    private async Task<bool> HashAsync(Guid recordId, string root, CancellationToken cancellationToken)
    {
        CancellationTokenSource current;

        lock (_gate)
            _current = current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            logger.LogDebug("[Library] Hashing {Folder}", root);

            var tree = await hasher.ComputeAsync(root, new TreeHashOptions { MaxParallelism = 2, GeneratedBy = "Lapis launcher" }, current.Token);
            var recorded = await store.SetBaseTreeHashAsync(recordId, root, tree.Root, cancellationToken);

            logger.LogInformation("[Library] {Folder} is {TreeHash}", root, tree.Root);

            return recorded;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A game launched: stop here, and pick it up after it exits
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _failed.Add(root);

            var detail = ex is TreeHashException hash ? string.Join("; ", hash.Issues.Take(3).Select(i => $"{i.Path}: {i.Message}")) : ex.Message;
            logger.LogWarning("[Library] {Folder} couldn't be hashed: {Detail}", root, detail);

            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (_current == current)
                    _current = null;
            }

            current.Dispose();
        }
    }

    /// <summary>Whether a launched game is still running (a launch that failed never sends its exit event).</summary>
    private bool AnyGameRunning()
    {
        var games = services.GetService<GameClient>();

        lock (_gate)
        {
            if (games != null)
                _running.RemoveWhere(id => !SafeIsRunning(games, id));

            return _running.Count > 0;
        }
    }

    private static bool SafeIsRunning(GameClient games, Guid id)
    {
        try
        {
            return games.IsRunning(id);
        }
        catch
        {
            return true;
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();

        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _subscriptions.Clear();
    }
}
