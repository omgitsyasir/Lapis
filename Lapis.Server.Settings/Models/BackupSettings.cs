using Lapis.SDK;

namespace Lapis.Server.Settings.Models;

public class BackupSettings
{
    public string StoragePath { get; set; } = AppPaths.GetConfigPath("Backups");
}