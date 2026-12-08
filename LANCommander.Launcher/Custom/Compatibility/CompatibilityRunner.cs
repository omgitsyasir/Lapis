using System;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>How a runner starts a Windows program.</summary>
public enum CompatibilityRunnerKind
{
    /// <summary><c>umu-run</c>: Proton (UMU-Proton, or <c>PROTONPATH</c>) inside the Steam Linux Runtime.</summary>
    Umu,

    /// <summary>A Proton build's <c>proton</c> script: GE-Proton, a custom tool, or Valve's.</summary>
    Proton,

    /// <summary>The system's <c>wine64</c> or <c>wine</c>.</summary>
    Wine,
}

/// <summary>
/// A compatibility runner found on this machine. <see cref="Id"/> is stable across scans
/// (<c>umu</c>, <c>proton:{folder name}</c>, <c>wine:{path}</c>) and is what settings store.
/// </summary>
/// <param name="Id">Stable key.</param>
/// <param name="Name">Display name, e.g. <c>GE-Proton9-20</c>.</param>
/// <param name="Kind">How it runs a program.</param>
/// <param name="ExecutablePath">The <c>umu-run</c> or <c>wine</c> binary, or the <c>proton</c> script.</param>
/// <param name="Source">Where it was found: <c>Custom</c> (compatibilitytools.d), <c>Steam</c> (steamapps/common), <c>System</c>.</param>
public sealed record CompatibilityRunner(string Id, string Name, CompatibilityRunnerKind Kind, string ExecutablePath, string Source)
{
    public const string UmuId = "umu";

    /// <summary>The Windows user a runner's prefix keeps profiles under: Proton's is always <c>steamuser</c>.</summary>
    public string PrefixUserName => Kind == CompatibilityRunnerKind.Wine ? Environment.UserName : "steamuser";

    /// <summary>Whether it's a Proton build, which takes <c>STEAM_COMPAT_*</c> and <c>PROTON_*</c> variables.</summary>
    public bool IsProtonBased => Kind != CompatibilityRunnerKind.Wine;

    public string Label => Kind switch
    {
        CompatibilityRunnerKind.Umu => "umu-run (UMU-Proton)",
        CompatibilityRunnerKind.Proton => $"{Name} ({Source})",
        _ => $"Wine ({ExecutablePath})",
    };

    public static string ProtonId(string folderName) => "proton:" + folderName;

    public static string WineId(string path) => "wine:" + path;
}

/// <summary>The runner choices besides a specific runner's <see cref="CompatibilityRunner.Id"/>.</summary>
public static class RunnerChoice
{
    /// <summary>Native Linux binaries run as they are; Windows ones through the best runner found.</summary>
    public const string Auto = "auto";

    /// <summary>Never wrapped.</summary>
    public const string Native = "native";

    public static bool IsAuto(string? value) => string.IsNullOrWhiteSpace(value) || string.Equals(value, Auto, StringComparison.OrdinalIgnoreCase);

    public static bool IsNative(string? value) => string.Equals(value, Native, StringComparison.OrdinalIgnoreCase);
}
