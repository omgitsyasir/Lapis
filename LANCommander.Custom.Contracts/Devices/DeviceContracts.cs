namespace LANCommander.Custom.Contracts.Devices;

/// <summary>
/// Request headers a Lapis launcher sends on every call to its server, naming the machine it runs on.
/// A stock server ignores them. The id is a random UUID the launcher keeps in its data folder; the
/// name defaults to the machine's host name and is the user's to change.
/// </summary>
public static class LapisDeviceHeaders
{
    public const string Id = "X-Lapis-Device-Id";

    /// <summary>The device's name, URI-escaped (it may hold any character).</summary>
    public const string Name = "X-Lapis-Device-Name";

    /// <summary>The operating system, e.g. <c>Windows 11 (10.0.26200)</c> or <c>Linux (SteamOS 3.6)</c>.</summary>
    public const string Os = "X-Lapis-Device-OS";

    /// <summary>The launcher's Lapis version.</summary>
    public const string LauncherVersion = "X-Lapis-Launcher-Version";

    /// <summary>Longest device name kept.</summary>
    public const int MaxNameLength = 128;
}

/// <summary>A machine one user plays on, as the server knows it.</summary>
public sealed class ClientDeviceInfo
{
    /// <summary>The launcher's device UUID (<see cref="LapisDeviceHeaders.Id"/>).</summary>
    public Guid DeviceId { get; set; }

    public string Name { get; set; } = "";

    public string? Os { get; set; }

    public string? LauncherVersion { get; set; }

    public DateTime FirstSeen { get; set; }

    public DateTime LastSeen { get; set; }

    /// <summary>How many of the user's cloud saves were uploaded from it.</summary>
    public int SaveCount { get; set; }
}

/// <summary>The calling user's devices, most recently seen first.</summary>
public sealed class ClientDevicesResponse
{
    public List<ClientDeviceInfo> Devices { get; set; } = [];
}

/// <summary>Registers (or refreshes) the calling launcher's device. Returns <see cref="ClientDeviceInfo"/>.</summary>
public sealed class ClientDeviceRegisterRequest
{
    public Guid DeviceId { get; set; }

    public string? Name { get; set; }

    public string? Os { get; set; }

    public string? LauncherVersion { get; set; }
}

/// <summary>Renames a device. Returns <see cref="ClientDeviceInfo"/>.</summary>
public sealed class ClientDeviceRenameRequest
{
    public string Name { get; set; } = "";
}

/// <summary>
/// Makes this launcher an existing device again, e.g. after reinstalling the OS: the saves and play
/// sessions recorded under <see cref="FromDeviceId"/> (the id the launcher made up when it started
/// fresh) move to the target device, and <see cref="FromDeviceId"/> is forgotten. Returns the target's
/// <see cref="ClientDeviceInfo"/>; the launcher then uses its id.
/// </summary>
public sealed class ClientDeviceLinkRequest
{
    public Guid FromDeviceId { get; set; }
}
