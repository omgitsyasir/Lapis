using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>What a game runs with: which controller is player one, whether the rest are hidden from it, and whether every DLC reads as owned.</summary>
public sealed record GameRuntimeSettings(int PrimaryController, bool IsolateController, bool UnlockAllDlc)
{
    public static readonly GameRuntimeSettings Default = new(0, false, true);
}

/// <summary>One game's own choices; null follows the defaults.</summary>
public sealed record GameRuntimeOverride(int? PrimaryController, bool? IsolateController, bool? UnlockAllDlc)
{
    public static readonly GameRuntimeOverride None = new(null, null, null);

    public bool IsEmpty => PrimaryController == null && IsolateController == null && UnlockAllDlc == null;
}

/// <summary>
/// The launcher-wide runtime defaults (Settings → Overlay) and each game's overrides (its Manage dialog, and the
/// overlay's Controllers tab), kept in <see cref="LapisStore"/>. Games get them as <c>LAPIS_PRIMARY_CONTROLLER</c>,
/// <c>LAPIS_ISOLATE_CONTROLLER</c> and <c>LAPIS_UNLOCK_ALL_DLC</c> through <see cref="Bridges.BridgeEnvironmentProcessStarter"/>.
/// </summary>
public sealed class LapisRuntimeOverrides(LapisStore store, ILogger<LapisRuntimeOverrides>? logger = null)
{
    public const string PrimaryControllerVariable = "LAPIS_PRIMARY_CONTROLLER";
    public const string IsolateControllerVariable = "LAPIS_ISOLATE_CONTROLLER";
    public const string UnlockAllDlcVariable = "LAPIS_UNLOCK_ALL_DLC";

    /// <summary>XInput has four slots; other APIs number from 0 too.</summary>
    public const int MaxControllerIndex = 15;

    private const string DefaultsKey = "runtime-defaults";
    private const string GamePrefix = "runtime-override:";

    /// <summary>Raised after a save, with the game, or null for the defaults.</summary>
    public event Action<Guid?>? Changed;

    public GameRuntimeSettings GetDefaults()
        => Read<GameRuntimeSettings>(DefaultsKey) is { } saved ? Clamp(saved) : GameRuntimeSettings.Default;

    public void SaveDefaults(GameRuntimeSettings settings)
    {
        store.Set(DefaultsKey, JsonSerializer.Serialize(Clamp(settings)));
        Changed?.Invoke(null);
    }

    public GameRuntimeOverride GetOverride(Guid gameId)
        => Read<GameRuntimeOverride>(GamePrefix + gameId.ToString("N")) ?? GameRuntimeOverride.None;

    /// <summary>Saves a game's overrides; all null forgets them.</summary>
    public void SaveOverride(Guid gameId, GameRuntimeOverride value)
    {
        if (value.PrimaryController is { } index)
            value = value with { PrimaryController = Math.Clamp(index, 0, MaxControllerIndex) };

        store.Set(GamePrefix + gameId.ToString("N"), value.IsEmpty ? null : JsonSerializer.Serialize(value));
        Changed?.Invoke(gameId);
    }

    /// <summary>The game's overrides over the defaults.</summary>
    public GameRuntimeSettings Resolve(Guid gameId) => Merge(GetDefaults(), GetOverride(gameId));

    public IReadOnlyDictionary<string, string> GetEnvironment(Guid gameId) => BuildEnvironment(Resolve(gameId));

    public static GameRuntimeSettings Merge(GameRuntimeSettings defaults, GameRuntimeOverride game) => new(
        game.PrimaryController ?? defaults.PrimaryController,
        game.IsolateController ?? defaults.IsolateController,
        game.UnlockAllDlc ?? defaults.UnlockAllDlc);

    /// <summary>The variables a game gets for <paramref name="settings"/>.</summary>
    public static IReadOnlyDictionary<string, string> BuildEnvironment(GameRuntimeSettings settings) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [PrimaryControllerVariable] = Math.Clamp(settings.PrimaryController, 0, MaxControllerIndex).ToString(System.Globalization.CultureInfo.InvariantCulture),
        [IsolateControllerVariable] = settings.IsolateController ? "1" : "0",
        [UnlockAllDlcVariable] = settings.UnlockAllDlc ? "1" : "0",
    };

    private static GameRuntimeSettings Clamp(GameRuntimeSettings s) => s with { PrimaryController = Math.Clamp(s.PrimaryController, 0, MaxControllerIndex) };

    private T? Read<T>(string key) where T : class
    {
        try
        {
            return store.Get(key) is { Length: > 0 } json ? JsonSerializer.Deserialize<T>(json) : null;
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Ignoring unreadable runtime settings {Key}", key);
            return null;
        }
    }
}
