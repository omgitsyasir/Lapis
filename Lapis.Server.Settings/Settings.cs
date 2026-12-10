using Lapis.Server.Settings.Models;

namespace Lapis.Server.Settings;

public class Settings : SDK.Models.Settings
{
    public ServerSettings Server { get; set; } = new();

    private static DriveInfo[] Drives = DriveInfo.GetDrives();
}