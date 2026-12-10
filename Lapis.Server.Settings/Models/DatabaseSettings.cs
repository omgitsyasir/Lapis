using Lapis.Server.Settings.Enums;

namespace Lapis.Server.Settings.Models;

public class DatabaseSettings
{
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Unknown;
    public string ConnectionString { get; set; } = String.Empty;
}