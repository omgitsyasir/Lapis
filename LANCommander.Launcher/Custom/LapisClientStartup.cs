using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.SDK.Plugins;
using LANCommander.SDK.Plugins.Events;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// Started once the launcher's services are built: whenever the launcher connects or a user signs in, it
/// probes the server's Lapis capabilities, refreshes the default Bridge Profile cache and sends queued
/// achievement unlocks; and it starts the <see cref="BridgeRuntime"/>, which follows game launches.
/// </summary>
public sealed class LapisClientStartup(
    IServiceProvider services,
    LapisCapabilityService capabilities,
    LapisUserContext user,
    BridgeProfileStore profiles,
    BridgeRuntime runtime,
    AchievementService achievements,
    ILogger<LapisClientStartup> logger) : IDisposable
{
    private readonly List<IDisposable> _subscriptions = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IConnectionClient? _connection;
    private int _started;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        runtime.Start();

        if (services.GetService<IPluginEventBus>() is { } bus)
        {
            _subscriptions.Add(bus.Subscribe<UserLoggedInEvent>((e, _) =>
            {
                user.Remember(e.UserId);
                return RefreshAsync("sign-in");
            }));
        }

        _connection = services.GetService<IConnectionClient>();

        if (_connection != null)
            _connection.OnConnect += OnConnect;

        // Already connected with a saved session: no event comes for that
        _ = Task.Run(() => RefreshAsync("startup"));
    }

    private void OnConnect(object? sender, EventArgs e) => _ = Task.Run(() => RefreshAsync("connect"));

    /// <summary>Probes, refreshes and syncs; one at a time, and never throws.</summary>
    public async Task RefreshAsync(string reason)
    {
        await _refreshLock.WaitAsync();

        try
        {
            if (!services.GetRequiredService<LapisApiClient>().IsOnline)
                return;

            var kind = await capabilities.ProbeAsync();

            logger.LogDebug("Lapis refresh on {Reason}: server is {Kind}", reason, kind);

            if (kind != LapisServerKind.Lapis)
                return;

            await user.GetUserIdAsync(refresh: true);

            // Before anything uploads, so the server knows this device's name
            if (services.GetService<Devices.LapisDeviceService>() is { } devices)
                await devices.RegisterAsync();

            await profiles.RefreshDefaultAsync();
            await achievements.SyncAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Lapis refresh on {Reason} failed", reason);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        if (_connection != null)
            _connection.OnConnect -= OnConnect;
    }
}
