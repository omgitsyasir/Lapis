using System;
using System.IO;
using System.Text.Json;
using LANCommander.SDK;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>Settings → Compatibility: the runner Windows games use, where their prefixes go, and Proton's switches.</summary>
/// <param name="DefaultRunner"><see cref="RunnerChoice.Auto"/>, <see cref="RunnerChoice.Native"/> or a runner's id.</param>
/// <param name="PrefixRoot">Each game's prefix is <c>{PrefixRoot}/{gameId}</c>; empty means <see cref="LapisCompatibilitySettings.DefaultPrefixRoot"/>.</param>
/// <param name="Dxvk">DXVK for Direct3D 9-11 (Proton's default); off sets <c>PROTON_USE_WINED3D=1</c>.</param>
/// <param name="Esync">eventfd synchronisation; off sets <c>PROTON_NO_ESYNC=1</c>, on sets <c>WINEESYNC=1</c> for Wine.</param>
/// <param name="Fsync">futex synchronisation; off sets <c>PROTON_NO_FSYNC=1</c>, on sets <c>WINEFSYNC=1</c> for Wine.</param>
public sealed record CompatibilityDefaults(string DefaultRunner, string PrefixRoot, bool Dxvk, bool Esync, bool Fsync)
{
    public static readonly CompatibilityDefaults Default = new(RunnerChoice.Auto, "", true, true, true);
}

/// <summary>
/// The compatibility defaults and each game's runner choice (Manage → Lapis Runtime), in <see cref="LapisStore"/>,
/// so they stay with the Lapis data folder rather than upstream's <c>Settings.yml</c>.
/// </summary>
public sealed class LapisCompatibilitySettings(LapisStore store, ILogger<LapisCompatibilitySettings>? logger = null)
{
    private const string DefaultsKey = "compat-defaults";
    private const string GamePrefix = "compat-runner:";

    /// <summary>Raised after a save, with the game, or null for the defaults.</summary>
    public event Action<Guid?>? Changed;

    /// <summary><c>{data folder}/prefixes</c>: <c>~/.local/share/Lapis/prefixes</c> on Linux.</summary>
    public static string DefaultPrefixRoot
    {
        get
        {
            try
            {
                return Path.Combine(AppPaths.GetConfigDirectory(), "prefixes");
            }
            catch (Exception)
            {
                return Path.Combine(LapisPaths.GetDataDirectory(), "prefixes");
            }
        }
    }

    public CompatibilityDefaults GetDefaults()
    {
        try
        {
            if (store.Get(DefaultsKey) is { Length: > 0 } json && JsonSerializer.Deserialize<CompatibilityDefaults>(json) is { } saved)
                return saved with { DefaultRunner = string.IsNullOrWhiteSpace(saved.DefaultRunner) ? RunnerChoice.Auto : saved.DefaultRunner, PrefixRoot = saved.PrefixRoot ?? "" };
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Ignoring unreadable compatibility defaults");
        }

        return CompatibilityDefaults.Default;
    }

    public void SaveDefaults(CompatibilityDefaults defaults)
    {
        store.Set(DefaultsKey, JsonSerializer.Serialize(defaults with { PrefixRoot = defaults.PrefixRoot?.Trim() ?? "" }));
        Changed?.Invoke(null);
    }

    /// <summary>Where prefixes go: the setting, with <c>~</c> expanded, else <see cref="DefaultPrefixRoot"/>.</summary>
    public string GetPrefixRoot() => ExpandHome(GetDefaults().PrefixRoot) is { Length: > 0 } root ? root : DefaultPrefixRoot;

    /// <summary>The game's own choice (Auto, Native or a runner id), or null to follow the default.</summary>
    public string? GetGameRunner(Guid gameId)
        => store.Get(GamePrefix + gameId.ToString("N")) is { Length: > 0 } value ? value : null;

    /// <summary>Saves a game's choice; null follows the default.</summary>
    public void SaveGameRunner(Guid gameId, string? runner)
    {
        store.Set(GamePrefix + gameId.ToString("N"), string.IsNullOrWhiteSpace(runner) ? null : runner);
        Changed?.Invoke(gameId);
    }

    /// <summary>The game's choice over the default.</summary>
    public string ResolveRunner(Guid gameId) => GetGameRunner(gameId) ?? GetDefaults().DefaultRunner;

    public static string ExpandHome(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        path = path.Trim();

        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "");

        return path;
    }
}
