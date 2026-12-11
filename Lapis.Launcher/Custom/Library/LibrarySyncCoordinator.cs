using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Records;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// Keeps <c>records.db</c> up to date from every <see cref="ILibraryProvider"/>: migrates it, then runs the
/// providers one after another in registration order (the server's first, so this computer's folders yield to
/// what it installed), at startup, after installs, uninstalls and sign-ins, when the active server or the local
/// library folders change, and when asked. Requests made while a sync runs become one more sync after it. Then
/// queues tree hashes. Never throws: records are an addition, and the launcher works without them.
/// </summary>
public sealed class LibrarySyncCoordinator(
    IServiceProvider services,
    GameRecordStore store,
    IEnumerable<ILibraryProvider> providers,
    ILogger<LibrarySyncCoordinator> logger) : IDisposable
{
    private readonly List<IDisposable> _subscriptions = new();
    private readonly List<System.Action> _unhook = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _queueGate = new();
    private bool _queued;
    private LibrarySyncReason _queuedReason;
    private int _started;

    public IReadOnlyList<ILibraryProvider> Providers { get; } = providers.ToList();

    /// <summary>Raised after each sync with the providers' combined result; on a background thread.</summary>
    public event Action<LibrarySyncResult>? Synced;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        if (services.GetService<IPluginEventBus>() is { } bus)
        {
            _subscriptions.Add(bus.Subscribe<GameInstalledEvent>((_, _) => { Request(LibrarySyncReason.Install); return Task.CompletedTask; }));
            _subscriptions.Add(bus.Subscribe<GameUninstalledEvent>((_, _) => { Request(LibrarySyncReason.Uninstall); return Task.CompletedTask; }));
            _subscriptions.Add(bus.Subscribe<UserLoggedInEvent>((_, _) => { Request(LibrarySyncReason.SignIn); return Task.CompletedTask; }));
        }

        if (services.GetService<ServerProfileService>() is { } profiles)
        {
            System.Action onActive = () => Request(LibrarySyncReason.SettingsChanged);
            profiles.ActiveChanged += onActive;
            _unhook.Add(() => profiles.ActiveChanged -= onActive);
        }

        if (services.GetService<LocalLibrarySettings>() is { } local)
        {
            System.Action onLocal = () => Request(LibrarySyncReason.SettingsChanged);
            local.Changed += onLocal;
            _unhook.Add(() => local.Changed -= onLocal);
        }

        Request(LibrarySyncReason.Startup);
    }

    /// <summary>Asks for a sync in the background; requests made before it starts are one sync.</summary>
    public void Request(LibrarySyncReason reason)
    {
        lock (_queueGate)
        {
            _queuedReason = reason;

            if (_queued)
                return;

            _queued = true;
        }

        _ = Task.Run(RunQueuedAsync);
    }

    /// <summary>Syncs now (after any sync already running) and returns the combined result.</summary>
    public async Task<LibrarySyncResult> SyncNowAsync(LibrarySyncReason reason, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);

        await _gate.WaitAsync(linked.Token);

        try
        {
            return await SyncCoreAsync(reason, linked.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RunQueuedAsync()
    {
        try
        {
            await _gate.WaitAsync(_stopping.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            LibrarySyncReason reason;

            lock (_queueGate)
            {
                _queued = false;
                reason = _queuedReason;
            }

            await SyncCoreAsync(reason, _stopping.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LibrarySyncResult> SyncCoreAsync(LibrarySyncReason reason, CancellationToken cancellationToken)
    {
        var total = LibrarySyncResult.Empty;

        try
        {
            await store.MigrateAsync(cancellationToken);

            foreach (var provider in Providers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (provider.State == LibraryProviderState.Unavailable)
                    continue;

                try
                {
                    total += await provider.SyncAsync(reason, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "[Library] {Provider} couldn't sync ({Reason})", provider.DisplayName, reason);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return total;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Library] Game records couldn't be updated ({Reason})", reason);
            return total;
        }

        try
        {
            Synced?.Invoke(total);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[Library] A sync listener failed");
        }

        services.GetService<TreeHashQueue>()?.Kick();

        // Covers, heroes and logos for record-only Steam games, saved so they show without a CDN
        if (services.GetService<RecordArtwork>() is { } artwork && services.GetService<GameRecordStore>() is { } records)
            _ = Task.Run(async () =>
            {
                try
                {
                    await artwork.BackfillAsync(await records.ListAsync(_stopping.Token), _stopping.Token);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "[Library] Artwork backfill stopped");
                }
            });

        return total;
    }

    public void Dispose()
    {
        _stopping.Cancel();

        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        foreach (var unhook in _unhook)
            unhook();

        _subscriptions.Clear();
        _unhook.Clear();
    }
}
