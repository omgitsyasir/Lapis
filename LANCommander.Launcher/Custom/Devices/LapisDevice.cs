using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Devices;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Devices;

/// <summary>
/// This computer as Lapis servers know it: a device id made once and kept in <c>lapis.db</c>, and a name,
/// <see cref="Environment.MachineName"/> unless the player changes it (here or on the server). Sent with every
/// request to the server in the <see cref="LapisDeviceHeaders"/>, so saves and play sessions record where they came from.
/// </summary>
public sealed class LapisDevice(LapisStore store, ILogger<LapisDevice>? logger = null)
{
    private const string StoreKey = "device";
    private readonly object _lock = new();
    private Saved? _saved;

    /// <summary>Raised after the id or name changes.</summary>
    public event Action? Changed;

    public Guid DeviceId => Load().DeviceId;

    /// <summary>The name in use: the saved one, else the machine name.</summary>
    public string Name => Load().Name is { Length: > 0 } name ? name : DefaultName;

    /// <summary>True while a name changed here hasn't reached the server yet.</summary>
    public bool NamePending => Load().NamePending;

    public static string DefaultName => Clean(Environment.MachineName) ?? "Lapis device";

    public static string Os
    {
        get
        {
            try
            {
                return RuntimeInformation.OSDescription.Trim();
            }
            catch
            {
                return Environment.OSVersion.ToString();
            }
        }
    }

    public static string LauncherVersion => LapisVersionInfo.Version;

    /// <summary>Renames this device here; the server is told by <see cref="LapisDeviceService"/>. Empty is the machine name.</summary>
    public void SetName(string? name)
    {
        var cleaned = Clean(name) ?? DefaultName;

        lock (_lock)
        {
            var saved = Load();

            if (saved.Name == cleaned && !saved.NamePending)
                return;

            Store(saved with { Name = cleaned, NamePending = true });
        }

        Changed?.Invoke();
    }

    /// <summary>The server has <paramref name="serverName"/> for this device; keeps it unless a rename here is waiting to be sent.</summary>
    public void AcceptServerName(string? serverName, bool sentPendingName = false)
    {
        var cleaned = Clean(serverName);

        if (cleaned == null)
            return;

        lock (_lock)
        {
            var saved = Load();

            if (saved.NamePending && !sentPendingName)
                return;

            if (saved.Name == cleaned && !saved.NamePending)
                return;

            Store(saved with { Name = cleaned, NamePending = false });
        }

        Changed?.Invoke();
    }

    /// <summary>Takes over a device the server already knows (a reinstall, a new data folder): its id and name.</summary>
    public void Adopt(Guid deviceId, string? name)
    {
        if (deviceId == Guid.Empty)
            return;

        lock (_lock)
            Store(new Saved(deviceId, Clean(name) ?? Load().Name, false));

        Changed?.Invoke();
    }

    /// <summary>
    /// A name the server takes: control characters dropped, trimmed, at most <see cref="LapisDeviceHeaders.MaxNameLength"/>
    /// characters; null when nothing is left.
    /// </summary>
    public static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var builder = new StringBuilder(name.Length);

        foreach (var c in name)
        {
            if (!char.IsControl(c))
                builder.Append(c);
        }

        var cleaned = builder.ToString().Trim();

        if (cleaned.Length > LapisDeviceHeaders.MaxNameLength)
            cleaned = cleaned[..LapisDeviceHeaders.MaxNameLength].TrimEnd();

        return cleaned.Length > 0 ? cleaned : null;
    }

    private Saved Load()
    {
        lock (_lock)
        {
            if (_saved != null)
                return _saved;

            try
            {
                if (store.Get(StoreKey) is { } json && JsonSerializer.Deserialize<Saved>(json) is { DeviceId: var id } saved && id != Guid.Empty)
                    return _saved = saved;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "This device's saved identity couldn't be read; making a new one");
            }

            var created = new Saved(Guid.NewGuid(), DefaultName, false);

            try
            {
                store.Set(StoreKey, JsonSerializer.Serialize(created));
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "This device's identity couldn't be saved");
            }

            return _saved = created;
        }
    }

    private void Store(Saved saved)
    {
        _saved = saved;

        try
        {
            store.Set(StoreKey, JsonSerializer.Serialize(saved));
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "This device's identity couldn't be saved");
        }
    }

    private sealed record Saved(Guid DeviceId, string Name, bool NamePending);
}
