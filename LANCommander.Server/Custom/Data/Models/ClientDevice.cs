namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// A machine one user plays on (Lapis-owned table <c>Lapis_ClientDevices</c>), known from the
/// <see cref="LANCommander.Custom.Contracts.Devices.LapisDeviceHeaders"/> its launcher sends. The same
/// machine used by two users is two rows.
/// </summary>
public class ClientDevice
{
    public Guid Id { get; set; }

    /// <summary>The upstream user (foreign key to <c>Users</c>, cascade on delete).</summary>
    public Guid UserId { get; set; }

    /// <summary>The launcher's device UUID.</summary>
    public Guid DeviceId { get; set; }

    public string Name { get; set; } = "";

    public string? Os { get; set; }

    public string? LauncherVersion { get; set; }

    public DateTime FirstSeen { get; set; }

    public DateTime LastSeen { get; set; }
}
