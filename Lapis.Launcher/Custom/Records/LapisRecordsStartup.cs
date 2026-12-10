using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Data;
using Lapis.Launcher.Records;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Records;

/// <summary>
/// Started with the Lapis client: migrates <c>records.db</c>, then, once upstream's own startup has migrated
/// <c>LANCommander.db</c>, adopts its games (<see cref="LegacyGameAdopter"/>), and again after each install or
/// uninstall. Never throws: records are an addition, and the launcher works without them.
/// </summary>
public sealed class LapisRecordsStartup(
    IServiceProvider services,
    GameRecordStore store,
    LegacyGameAdopter adopter,
    ILogger<LapisRecordsStartup> logger) : IDisposable
{
    /// <summary>How long adoption waits for upstream's <c>LANCommander.db</c> migrations before giving up for this run.</summary>
    private static readonly TimeSpan LegacyMigrationWait = TimeSpan.FromMinutes(5);

    private readonly List<IDisposable> _subscriptions = new();
    private readonly CancellationTokenSource _stopping = new();
    private int _started;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        if (services.GetService<IPluginEventBus>() is { } bus)
        {
            _subscriptions.Add(bus.Subscribe<GameInstalledEvent>((_, _) => { Adopt("install"); return Task.CompletedTask; }));
            _subscriptions.Add(bus.Subscribe<GameUninstalledEvent>((_, _) => { Adopt("uninstall"); return Task.CompletedTask; }));
            _subscriptions.Add(bus.Subscribe<UserLoggedInEvent>((_, _) => { Adopt("sign-in"); return Task.CompletedTask; }));
        }

        Adopt("startup");
    }

    private void Adopt(string reason) => _ = Task.Run(() => AdoptAsync(reason, _stopping.Token));

    internal async Task AdoptAsync(string reason, CancellationToken cancellationToken)
    {
        try
        {
            await store.MigrateAsync(cancellationToken);

            using var scope = services.CreateScope();

            var legacy = scope.ServiceProvider.GetService<DatabaseContext>();

            if (legacy == null || !await WaitForLegacyMigrationsAsync(legacy, cancellationToken))
                return;

            logger.LogDebug("[Records] Adopting LANCommander.db games ({Reason})", reason);

            await adopter.AdoptAsync(legacy, CurrentServerKey(), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Records] Game records couldn't be updated ({Reason})", reason);
        }
    }

    /// <summary>Upstream migrates LANCommander.db during its own startup, after this has started.</summary>
    private async Task<bool> WaitForLegacyMigrationsAsync(DatabaseContext legacy, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + LegacyMigrationWait;

        while (true)
        {
            try
            {
                if (!(await legacy.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
                    return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "[Records] LANCommander.db isn't readable yet");
            }

            if (DateTime.UtcNow > deadline)
            {
                logger.LogWarning("[Records] LANCommander.db still has pending migrations; its games will be adopted on the next install or start");
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private string CurrentServerKey()
    {
        try
        {
            return LegacyGameAdopter.ServerKey(services.GetService<ISettingsProvider>()?.CurrentValue.Authentication.ServerAddress);
        }
        catch
        {
            return "";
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
