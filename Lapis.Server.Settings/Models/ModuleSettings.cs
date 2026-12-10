using Lapis.SDK;

namespace Lapis.Server.Settings.Models;

public class ModuleSettings
{
    public string StoragePath { get; set; } = AppPaths.GetConfigPath("Modules");
}
