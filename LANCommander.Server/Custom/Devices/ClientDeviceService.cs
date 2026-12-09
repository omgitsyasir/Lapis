using LANCommander.Custom.Contracts.Devices;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Devices;

/// <summary>
/// The machines each user plays on (<c>Lapis_ClientDevices</c>), learned from the
/// <see cref="LapisDeviceHeaders"/> Lapis launchers send, and renamed or linked by their users.
/// </summary>
public sealed class ClientDeviceService(LapisDatabase database, ILogger<ClientDeviceService> logger)
{
    /// <summary>How stale <see cref="ClientDevice.LastSeen"/> may get before a request refreshes it.</summary>
    static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    /// <summary>The device a request names in its headers, or null when it names none.</summary>
    public static ClientDeviceRegisterRequest? ReadHeaders(HttpContext? context)
    {
        var headers = context?.Request.Headers;

        if (headers == null || !Guid.TryParse(headers[LapisDeviceHeaders.Id].ToString(), out var deviceId) || deviceId == Guid.Empty)
            return null;

        return new ClientDeviceRegisterRequest
        {
            DeviceId = deviceId,
            Name = Unescape(headers[LapisDeviceHeaders.Name].ToString()),
            Os = Clip(headers[LapisDeviceHeaders.Os].ToString(), 128),
            LauncherVersion = Clip(headers[LapisDeviceHeaders.LauncherVersion].ToString(), 64),
        };
    }

    /// <summary>
    /// Finds the user's device, adding it when new. Its name is only taken from the request when the
    /// device is new (a rename on the server sticks); OS and launcher version always are.
    /// </summary>
    public async Task<ClientDevice> RegisterAsync(Guid userId, ClientDeviceRegisterRequest request, CancellationToken cancellationToken = default)
    {
        if (request.DeviceId == Guid.Empty)
            throw new ArgumentException("A device id is required.", nameof(request));

        await using var context = await database.CreateAsync(cancellationToken);
        var now = DateTime.UtcNow;

        var device = await context.ClientDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == request.DeviceId, cancellationToken);

        if (device == null)
        {
            device = new ClientDevice
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                DeviceId = request.DeviceId,
                Name = CleanName(request.Name) ?? "Unnamed device",
                FirstSeen = now,
            };

            context.ClientDevices.Add(device);
        }
        else if (now - device.LastSeen < TouchInterval
                 && device.Os == (Clip(request.Os, 128) ?? device.Os)
                 && device.LauncherVersion == (Clip(request.LauncherVersion, 64) ?? device.LauncherVersion))
        {
            return device;
        }

        device.Os = Clip(request.Os, 128) ?? device.Os;
        device.LauncherVersion = Clip(request.LauncherVersion, 64) ?? device.LauncherVersion;
        device.LastSeen = now;

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (device.FirstSeen == now)
        {
            // Two requests from a new device raced; the other one added it
            return await context.ClientDevices.AsNoTracking().FirstAsync(d => d.UserId == userId && d.DeviceId == request.DeviceId, cancellationToken);
        }

        return device;
    }

    /// <summary>The device a request names, registered; null when it names none or registering fails.</summary>
    public async Task<ClientDevice?> FromRequestAsync(HttpContext? httpContext, Guid userId, CancellationToken cancellationToken = default)
    {
        if (ReadHeaders(httpContext) is not { } request)
            return null;

        try
        {
            return await RegisterAsync(userId, request, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record device {DeviceId} of user {UserId}", request.DeviceId, userId);
            return null;
        }
    }

    public async Task<List<ClientDeviceInfo>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var devices = await context.ClientDevices.AsNoTracking()
            .Where(d => d.UserId == userId)
            .OrderByDescending(d => d.LastSeen)
            .ToListAsync(cancellationToken);

        var ids = devices.Select(d => d.Id).ToList();
        var saveCounts = await context.SaveMetadata.AsNoTracking()
            .Where(m => m.ClientDeviceId != null && ids.Contains(m.ClientDeviceId.Value))
            .GroupBy(m => m.ClientDeviceId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        return devices.Select(d => ToInfo(d, saveCounts.GetValueOrDefault(d.Id))).ToList();
    }

    public async Task<ClientDeviceInfo?> RenameAsync(Guid userId, Guid deviceId, string name, CancellationToken cancellationToken = default)
    {
        if (CleanName(name) is not { } clean)
            throw new ArgumentException("A device needs a name.", nameof(name));

        await using var context = await database.CreateAsync(cancellationToken);
        var device = await context.ClientDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == deviceId, cancellationToken);

        if (device == null)
            return null;

        device.Name = clean;
        await context.SaveChangesAsync(cancellationToken);

        return ToInfo(device, 0);
    }

    /// <summary>Forgets a device. Its saves stay, with no device; its play sessions lose theirs.</summary>
    public async Task<bool> DeleteAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);
        var device = await context.ClientDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == deviceId, cancellationToken);

        if (device == null)
            return false;

        // Done here as well as by the foreign keys, so it holds whatever the engine enforces
        await context.SaveMetadata.Where(m => m.ClientDeviceId == device.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.ClientDeviceId, (Guid?)null), cancellationToken);
        await context.PlaySessionDevices.Where(p => p.ClientDeviceId == device.Id).ExecuteDeleteAsync(cancellationToken);

        context.ClientDevices.Remove(device);
        await context.SaveChangesAsync(cancellationToken);

        return true;
    }

    /// <summary>
    /// Makes the launcher that registered as <paramref name="fromDeviceId"/> the existing
    /// <paramref name="targetDeviceId"/>: its saves and sessions move over and it is forgotten.
    /// </summary>
    public async Task<ClientDeviceInfo?> LinkAsync(Guid userId, Guid targetDeviceId, Guid fromDeviceId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);
        var target = await context.ClientDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == targetDeviceId, cancellationToken);

        if (target == null)
            return null;

        if (fromDeviceId != Guid.Empty && fromDeviceId != targetDeviceId
            && await context.ClientDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceId == fromDeviceId, cancellationToken) is { } from)
        {
            await context.SaveMetadata.Where(m => m.ClientDeviceId == from.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.ClientDeviceId, (Guid?)target.Id), cancellationToken);
            await context.PlaySessionDevices.Where(p => p.ClientDeviceId == from.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.ClientDeviceId, target.Id), cancellationToken);

            target.Os = from.Os ?? target.Os;
            target.LauncherVersion = from.LauncherVersion ?? target.LauncherVersion;
            context.ClientDevices.Remove(from);

            logger.LogInformation("Linked device {FromDeviceId} of user {UserId} to {DeviceId} ({Name})", fromDeviceId, userId, targetDeviceId, target.Name);
        }

        target.LastSeen = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);

        return ToInfo(target, await context.SaveMetadata.CountAsync(m => m.ClientDeviceId == target.Id, cancellationToken));
    }

    public static ClientDeviceInfo ToInfo(ClientDevice device, int saveCount) => new()
    {
        DeviceId = device.DeviceId,
        Name = device.Name,
        Os = device.Os,
        LauncherVersion = device.LauncherVersion,
        FirstSeen = device.FirstSeen,
        LastSeen = device.LastSeen,
        SaveCount = saveCount,
    };

    static string? Unescape(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        try
        {
            return CleanName(Uri.UnescapeDataString(value));
        }
        catch (UriFormatException)
        {
            return CleanName(value);
        }
    }

    /// <summary>Trimmed, without control characters, at most <see cref="LapisDeviceHeaders.MaxNameLength"/>; null when empty.</summary>
    public static string? CleanName(string? name)
    {
        if (name == null)
            return null;

        var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();

        return clean.Length == 0 ? null : Clip(clean, LapisDeviceHeaders.MaxNameLength);
    }

    static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.Trim();

        return value.Length <= max ? value : value[..max];
    }
}
