using Lapis.Launcher.Records;
using Lapis.SDK;

namespace Lapis.Launcher.Services.Catalog;

/// <summary>
/// The active server's key (<see cref="ServerCatalogWriter.ServerKey"/>: scheme, host and port, lowercase), or empty
/// when no server is set up. The launcher's server profiles replace this with the active profile's address.
/// </summary>
public interface IServerKeySource
{
    string Current { get; }
}

/// <summary>The server address in <c>Settings.yml</c>, which the launcher keeps as the active profile's mirror.</summary>
public sealed class SettingsServerKeySource(SettingsProvider<Settings.Settings>? settings) : IServerKeySource
{
    public string Current
    {
        get
        {
            try
            {
                return ServerCatalogWriter.ServerKey(settings?.CurrentValue?.Authentication?.ServerAddress);
            }
            catch
            {
                return "";
            }
        }
    }
}

/// <summary>A fixed key, for tests and tools.</summary>
public sealed class FixedServerKeySource(string key) : IServerKeySource
{
    public string Current { get; set; } = ServerCatalogWriter.NormalizeServerKey(key);
}
