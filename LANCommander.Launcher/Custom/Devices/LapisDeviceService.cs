using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Devices;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Devices;

/// <summary>
/// Keeps <see cref="LapisDevice"/> and the server in step: registers this device on connect and sign-in
/// (taking a name the server was given, unless a rename here is waiting), sends renames, lists the user's
/// other devices and links this launcher to one of them. Only against a server that lists
/// <see cref="LapisApi.Features.Devices"/>; never throws.
/// </summary>
public sealed class LapisDeviceService(LapisDevice device, LapisApiClient api, LapisCapabilityService capabilities, ILogger<LapisDeviceService> logger)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public bool IsAvailable => api.IsOnline && capabilities.Kind == LapisServerKind.Lapis && capabilities.Has(LapisApi.Features.Devices);

    /// <summary>Registers this device, then sends a rename made here while offline.</summary>
    public async Task<ClientDeviceInfo?> RegisterAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
            return null;

        await _lock.WaitAsync(cancellationToken);

        try
        {
            var result = await api.PostAsync<ClientDeviceInfo>(LapisApi.Routes.RegisterDevice, new ClientDeviceRegisterRequest
            {
                DeviceId = device.DeviceId,
                Name = device.Name,
                Os = LapisDevice.Os,
                LauncherVersion = LapisDevice.LauncherVersion,
            }, cancellationToken);

            if (!result.Succeeded)
            {
                logger.LogDebug("[Sync] Device registration answered {Status}", result.Status);
                return null;
            }

            var info = result.Data!;

            if (device.NamePending && info.Name != device.Name)
                return await SendNameAsync(cancellationToken) ?? info;

            device.AcceptServerName(info.Name);
            return info;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Renames this device here and, when it can, on the server.</summary>
    public async Task<bool> RenameAsync(string? name, CancellationToken cancellationToken = default)
    {
        device.SetName(name);

        if (!IsAvailable)
            return false;

        await _lock.WaitAsync(cancellationToken);

        try
        {
            return await SendNameAsync(cancellationToken) != null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The user's devices on the server, this one first; empty when it can't say.</summary>
    public async Task<IReadOnlyList<ClientDeviceInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
            return [];

        var result = await api.GetAsync<ClientDevicesResponse>(LapisApi.Routes.Devices, cancellationToken: cancellationToken);

        return result.Succeeded
            ? result.Data!.Devices.OrderByDescending(d => d.DeviceId == device.DeviceId).ThenByDescending(d => d.LastSeen).ToList()
            : [];
    }

    /// <summary>
    /// Makes this launcher the server's device <paramref name="targetDeviceId"/>: the server moves this device's
    /// saves and sessions to it and forgets this one, and this launcher takes its id and name.
    /// </summary>
    public async Task<ClientDeviceInfo?> LinkAsync(Guid targetDeviceId, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || targetDeviceId == Guid.Empty || targetDeviceId == device.DeviceId)
            return null;

        await _lock.WaitAsync(cancellationToken);

        try
        {
            var result = await api.PostAsync<ClientDeviceInfo>(LapisApi.Routes.LinkDevice(targetDeviceId),
                new ClientDeviceLinkRequest { FromDeviceId = device.DeviceId }, cancellationToken);

            if (!result.Succeeded)
            {
                logger.LogWarning("[Sync] Linking to device {DeviceId} answered {Status}", targetDeviceId, result.Status);
                return null;
            }

            device.Adopt(result.Data!.DeviceId, result.Data.Name);
            logger.LogInformation("[Sync] This launcher is now device {DeviceId} ({Name})", result.Data.DeviceId, result.Data.Name);

            return result.Data;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<ClientDeviceInfo?> SendNameAsync(CancellationToken cancellationToken)
    {
        var name = device.Name;
        var result = await api.PutAsync<ClientDeviceInfo>(LapisApi.Routes.Device(device.DeviceId), new ClientDeviceRenameRequest { Name = name }, cancellationToken);

        if (!result.Succeeded)
        {
            logger.LogDebug("[Sync] Device rename answered {Status}", result.Status);
            return null;
        }

        // A rename made while this one was in flight stays pending
        if (device.Name == name)
            device.AcceptServerName(result.Data!.Name, sentPendingName: true);

        return result.Data;
    }
}
