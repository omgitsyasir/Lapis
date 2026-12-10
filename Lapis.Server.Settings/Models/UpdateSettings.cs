using Lapis.Server.Settings.Enums;

namespace Lapis.Server.Settings.Models;

public class UpdateSettings
{
    public string StoragePath { get; set; } = "Updates";
    public ReleaseChannel ReleaseChannel { get; set; } = ReleaseChannel.Stable;
}