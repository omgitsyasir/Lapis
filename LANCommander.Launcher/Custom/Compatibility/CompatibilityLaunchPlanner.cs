using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>Everything the planner needs about one launch. Pure data, so tests can build it.</summary>
public sealed record CompatibilityLaunchRequest(
    Guid GameId,
    string FileName,
    string Arguments,
    ExecutableKind Kind,
    string RunnerChoice,
    IReadOnlyList<CompatibilityRunner> Runners,
    CompatibilityDefaults Defaults,
    string PrefixRoot,
    string SteamClientInstallPath,
    string? AppId = null,
    string? ExistingDllOverrides = null,
    bool IsLinux = true,
    bool RelaysPipes = false);

/// <summary>How a game starts: as it is, or through <see cref="Runner"/> in its own prefix.</summary>
public sealed record CompatibilityLaunchPlan(
    bool Wrap,
    string Reason,
    CompatibilityRunner? Runner = null,
    string FileName = "",
    string Arguments = "",
    IReadOnlyDictionary<string, string>? Environment = null,
    string? CompatDataPath = null)
{
    /// <summary>The Wine prefix itself (where <c>drive_c</c> is): <c>{CompatDataPath}/pfx</c> for every runner.</summary>
    public string? WinePrefix => CompatDataPath == null ? null : CompatibilityLaunchPlanner.WinePrefixFor(CompatDataPath);

    public static CompatibilityLaunchPlan Native(string reason) => new(false, reason);
}

/// <summary>
/// Decides whether a launch on Linux goes through a compatibility runner, and builds its command and
/// environment. In Auto, ELF binaries and scripts run natively and Windows programs (<c>MZ</c>) go through the
/// best runner found; Native never wraps; a specific runner wraps Windows programs only. A file that is already
/// a wrapper (a server-attached umu/Proton shim rewrote the launch) is not a Windows program, so it is never
/// wrapped twice.
/// </summary>
public static class CompatibilityLaunchPlanner
{
    /// <summary>gbe_fork's <c>steam_api(64).dll</c> beside the game must win over Wine's and Proton's built-in stubs.</summary>
    public const string SteamApiOverrides = "steam_api64=n,b;steam_api=n,b";

    public const string ProtonGameVerb = "waitforexitandrun";

    /// <summary>
    /// The game's verb when a pipe relay shares its prefix. <c>waitforexitandrun</c> first runs <c>wineserver -w</c>,
    /// which would wait for the relay's wineserver, and the relay only ends when the game does; <c>run</c> doesn't wait,
    /// so the game and the relay share one wineserver whichever starts first.
    /// </summary>
    public const string ProtonRelayVerb = "run";

    public static CompatibilityLaunchPlan Plan(CompatibilityLaunchRequest request)
    {
        if (!request.IsLinux)
            return CompatibilityLaunchPlan.Native("not Linux");

        if (RunnerChoice.IsNative(request.RunnerChoice))
            return CompatibilityLaunchPlan.Native("runner set to Native");

        if (request.Kind != ExecutableKind.Windows)
            return CompatibilityLaunchPlan.Native(request.Kind switch
            {
                ExecutableKind.Elf => "Linux ELF binary",
                ExecutableKind.Script => "shell script",
                _ => "not a Windows program",
            });

        var runner = SelectRunner(request.RunnerChoice, request.Runners, out var note);

        if (runner == null)
            return CompatibilityLaunchPlan.Native("Windows program, but no Proton, umu-run or Wine was found");

        var compatData = CompatDataPathFor(request.PrefixRoot, request.GameId);
        var verb = request.RelaysPipes ? ProtonRelayVerb : ProtonGameVerb;
        var (fileName, arguments) = BuildCommand(runner, request.FileName, request.Arguments, verb);
        var environment = BuildEnvironment(runner, compatData, request.SteamClientInstallPath, request.AppId, request.Defaults, request.ExistingDllOverrides);

        // umu-run takes the verb from the environment rather than the command line
        if (request.RelaysPipes && runner.Kind == CompatibilityRunnerKind.Umu)
            environment["PROTON_VERB"] = ProtonRelayVerb;

        return new CompatibilityLaunchPlan(true, note ?? $"Windows program through {runner.Label}", runner, fileName, arguments, environment, compatData);
    }

    /// <summary>The runner for a choice: Auto's pick, the named one, or Auto's when the named one is gone.</summary>
    public static CompatibilityRunner? SelectRunner(string? choice, IReadOnlyList<CompatibilityRunner> runners, out string? note)
    {
        note = null;

        if (RunnerChoice.IsNative(choice))
            return null;

        if (!RunnerChoice.IsAuto(choice))
        {
            if (runners.FirstOrDefault(r => string.Equals(r.Id, choice, StringComparison.Ordinal)) is { } chosen)
                return chosen;

            var fallback = CompatibilityRuntimeScanner.Auto(runners);
            note = fallback == null ? null : $"runner '{choice}' not found; using {fallback.Label}";

            return fallback;
        }

        return CompatibilityRuntimeScanner.Auto(runners);
    }

    public static string CompatDataPathFor(string prefixRoot, Guid gameId) => Path.Combine(prefixRoot, gameId.ToString());

    public static string WinePrefixFor(string compatDataPath) => Path.Combine(compatDataPath, "pfx");

    /// <summary>
    /// The command that runs <paramref name="target"/> (a Windows program, or a Wine built-in such as
    /// <c>winecfg</c>) through <paramref name="runner"/>: <c>umu-run "{target}" {args}</c>,
    /// <c>proton {verb} "{target}" {args}</c>, <c>wine "{target}" {args}</c>.
    /// </summary>
    public static (string FileName, string Arguments) BuildCommand(CompatibilityRunner runner, string target, string? arguments, string protonVerb = ProtonGameVerb)
    {
        var builder = new StringBuilder();

        if (runner.Kind == CompatibilityRunnerKind.Proton)
            builder.Append(protonVerb).Append(' ');

        builder.Append(Quote(target));

        if (!string.IsNullOrWhiteSpace(arguments))
            builder.Append(' ').Append(arguments.Trim());

        return (runner.ExecutablePath, builder.ToString());
    }

    /// <summary>
    /// The variables a runner needs: <c>STEAM_COMPAT_DATA_PATH</c>, <c>STEAM_COMPAT_CLIENT_INSTALL_PATH</c>,
    /// <c>GAMEID</c> (<c>umu-{appId}</c>, else <c>0</c>) and the app id for Proton builds; <c>WINEPREFIX</c>
    /// (<c>{compatData}/pfx</c>) for Wine and umu; <c>WINEDLLOVERRIDES</c> with the Steam API overrides merged in;
    /// and the DXVK / esync / fsync switches.
    /// </summary>
    public static Dictionary<string, string> BuildEnvironment(
        CompatibilityRunner runner, string compatDataPath, string steamClientInstallPath, string? appId, CompatibilityDefaults defaults, string? existingDllOverrides)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var hasAppId = !string.IsNullOrWhiteSpace(appId) && appId.All(char.IsDigit);

        if (runner.IsProtonBased)
        {
            environment["STEAM_COMPAT_DATA_PATH"] = compatDataPath;
            environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steamClientInstallPath;
            environment["GAMEID"] = hasAppId ? "umu-" + appId : "0";

            if (hasAppId)
            {
                environment["STEAM_COMPAT_APP_ID"] = appId!;
                environment["SteamAppId"] = appId!;
                environment["SteamGameId"] = appId!;
            }

            if (!defaults.Dxvk)
                environment["PROTON_USE_WINED3D"] = "1";

            if (!defaults.Esync)
                environment["PROTON_NO_ESYNC"] = "1";

            if (!defaults.Fsync)
                environment["PROTON_NO_FSYNC"] = "1";
        }
        else
        {
            if (defaults.Esync)
                environment["WINEESYNC"] = "1";

            if (defaults.Fsync)
                environment["WINEFSYNC"] = "1";
        }

        // umu takes the prefix from WINEPREFIX (and links pfx inside it), so drive_c is {compatData}/pfx/drive_c for all three
        if (runner.Kind != CompatibilityRunnerKind.Proton)
            environment["WINEPREFIX"] = WinePrefixFor(compatDataPath);

        environment["WINEDLLOVERRIDES"] = MergeDllOverrides(existingDllOverrides, SteamApiOverrides);

        return environment;
    }

    /// <summary>
    /// Merges <paramref name="required"/> into a <c>WINEDLLOVERRIDES</c> value. Entries are
    /// <c>dll[,dll...]=mode</c> separated by <c>;</c>; a dll the required entries name is taken out of the existing
    /// ones (and an entry left with no dll dropped), so the required mode always wins and nothing is listed twice.
    /// </summary>
    public static string MergeDllOverrides(string? existing, string required)
    {
        var requiredEntries = SplitEntries(required);
        var requiredDlls = requiredEntries.SelectMany(e => e.Dlls).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();

        foreach (var (dlls, mode) in SplitEntries(existing))
        {
            var remaining = dlls.Where(d => !requiredDlls.Contains(d)).ToList();

            if (remaining.Count > 0)
                kept.Add(mode == null ? string.Join(',', remaining) : $"{string.Join(',', remaining)}={mode}");
        }

        kept.AddRange(requiredEntries.Select(e => e.Mode == null ? string.Join(',', e.Dlls) : $"{string.Join(',', e.Dlls)}={e.Mode}"));

        return string.Join(';', kept);
    }

    private static List<(List<string> Dlls, string? Mode)> SplitEntries(string? value)
    {
        var entries = new List<(List<string>, string?)>();

        foreach (var raw in (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = raw.IndexOf('=');
            var names = equals < 0 ? raw : raw[..equals];
            var mode = equals < 0 ? null : raw[(equals + 1)..].Trim();
            var dlls = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            if (dlls.Count > 0)
                entries.Add((dlls, mode));
        }

        return entries;
    }

    /// <summary>Quotes an argument for <see cref="System.Diagnostics.ProcessStartInfo.Arguments"/> (which .NET splits Windows-style on every OS).</summary>
    public static string Quote(string value)
    {
        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"']) < 0)
            return value;

        var builder = new StringBuilder("\"");
        var backslashes = 0;

        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
                builder.Append('\\', backslashes * 2 + 1).Append('"');
            else
                builder.Append('\\', backslashes).Append(c);

            backslashes = 0;
        }

        return builder.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
