namespace LANCommander.Server.Custom.Data.Models;

/// <summary>
/// The device an upstream play session was played on (Lapis-owned table <c>Lapis_PlaySessionDevices</c>,
/// removed with the session or the device).
/// </summary>
public class PlaySessionDevice
{
    /// <summary>The upstream session (primary key, foreign key to <c>PlaySessions</c>, cascade on delete).</summary>
    public Guid PlaySessionId { get; set; }

    public Guid ClientDeviceId { get; set; }

    public ClientDevice? ClientDevice { get; set; }
}
