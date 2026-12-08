using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.SDK.Abstractions;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Extensions;
using LANCommander.SDK.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>
/// The Linux compatibility layer: finds runners, decides per launch whether a game runs natively or through
/// Proton / umu-run / Wine in its own prefix (<c>{PrefixRoot}/{gameId}</c>), rewrites the start info to do it,
/// predicts that decision before launch (so bridges can relay a named pipe and save sync can find the prefix),
/// and backs the prefix actions in Manage → Lapis Runtime. Does nothing on Windows or macOS.
/// </summary>
public sealed class LapisCompatibility
{
    private readonly LapisCompatibilitySettings _settings;
    private readonly IServiceProvider _services;
    private readonly ILogger<LapisCompatibility> _logger;
    private readonly LapisDevTrace? _trace;
    private readonly Func<CompatibilityRuntimeScanner> _scannerFactory;
    private readonly object _lock = new();
    private IReadOnlyList<CompatibilityRunner>? _runners;
    private string? _steamClientPath;

    public LapisCompatibility(
        LapisCompatibilitySettings settings,
        IServiceProvider services,
        ILogger<LapisCompatibility> logger,
        LapisDevTrace? trace = null,
        Func<CompatibilityRuntimeScanner>? scannerFactory = null)
    {
        _settings = settings;
        _services = services;
        _logger = logger;
        _trace = trace;
        _scannerFactory = scannerFactory ?? CompatibilityRuntimeScanner.ForCurrentUser;

        SaveEnvironment = new PrefixSaveEnvironment(ResolveSavePrefixAsync, services.GetService<ILogger<PrefixSaveEnvironment>>());
    }

    /// <summary>Only Linux wraps games.</summary>
    public static bool IsSupported => OperatingSystem.IsLinux();

    public LapisCompatibilitySettings Settings => _settings;

    /// <summary>Points the save variables at the prefix of the game being synced.</summary>
    public PrefixSaveEnvironment SaveEnvironment { get; }

    /// <summary>The runners found at the last scan, in Auto's order; scans once on first use.</summary>
    public IReadOnlyList<CompatibilityRunner> GetRunners()
    {
        lock (_lock)
        {
            if (_runners == null)
                Rescan();

            return _runners!;
        }
    }

    public IReadOnlyList<CompatibilityRunner> Rescan()
    {
        lock (_lock)
        {
            if (!IsSupported)
            {
                _runners = [];
                return _runners;
            }

            try
            {
                var scanner = _scannerFactory();
                _runners = scanner.Scan();
                _steamClientPath = scanner.GetSteamClientInstallPath();
                _logger.LogInformation("[Compat] Found {Count} compatibility runner(s): {Runners}",
                    _runners.Count, _runners.Count == 0 ? "none" : string.Join(", ", _runners.Select(r => r.Label)));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Compat] Couldn't scan for compatibility runners");
                _runners = [];
            }

            return _runners;
        }
    }

    public string SteamClientInstallPath
    {
        get
        {
            GetRunners();
            return _steamClientPath ?? _scannerFactory().GetSteamClientInstallPath();
        }
    }

    public string GetCompatDataPath(Guid gameId) => CompatibilityLaunchPlanner.CompatDataPathFor(_settings.GetPrefixRoot(), gameId);

    /// <summary>The runner a game uses for Windows programs, or null for Native or none found.</summary>
    public CompatibilityRunner? GetGameRunner(Guid gameId, out string? note)
        => CompatibilityLaunchPlanner.SelectRunner(_settings.ResolveRunner(gameId), GetRunners(), out note);

    /// <summary>The plan for a launch the SDK is about to make; never throws.</summary>
    /// <param name="relaysPipes">A pipe relay will share the game's prefix, so Proton mustn't wait for other Wine processes first.</param>
    public CompatibilityLaunchPlan Plan(GameProcessStartContext context, bool relaysPipes = false)
    {
        if (!IsSupported)
            return CompatibilityLaunchPlan.Native("not Linux");

        try
        {
            var startInfo = context.StartInfo;
            var path = ResolveFile(startInfo.FileName, startInfo.WorkingDirectory, context.InstallDirectory);
            var kind = ExecutableKindDetector.Detect(path);

            startInfo.Environment.TryGetValue("WINEDLLOVERRIDES", out var existingOverrides);

            return CompatibilityLaunchPlanner.Plan(new CompatibilityLaunchRequest(
                context.GameId,
                startInfo.FileName,
                startInfo.Arguments,
                kind,
                _settings.ResolveRunner(context.GameId),
                GetRunners(),
                _settings.GetDefaults(),
                _settings.GetPrefixRoot(),
                SteamClientInstallPath,
                FindAppId(context.Manifest, path, startInfo.Environment),
                existingOverrides,
                RelaysPipes: relaysPipes));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Compat] Couldn't plan game {GameId}'s launch; starting it as it is", context.GameId);
            return CompatibilityLaunchPlan.Native("planning failed");
        }
    }

    /// <summary>Rewrites the start info to run through the plan's runner, and makes the game's prefix folder.</summary>
    public void Apply(GameProcessStartContext context, CompatibilityLaunchPlan plan)
    {
        var startInfo = context.StartInfo;

        // Wine sets these itself; the launcher's own copies are only for save sync
        PrefixSaveEnvironment.RemoveFrom(startInfo.Environment);

        if (!plan.Wrap)
        {
            _trace?.Launch($"[Compat] Game {context.GameId} runs natively: {plan.Reason}");
            return;
        }

        Directory.CreateDirectory(plan.CompatDataPath!);

        var original = $"{startInfo.FileName} {startInfo.Arguments}".Trim();

        startInfo.UseShellExecute = false;
        startInfo.FileName = plan.FileName;
        startInfo.Arguments = plan.Arguments;

        foreach (var (name, value) in plan.Environment!)
            startInfo.Environment[name] = value;

        SaveEnvironment.Activate(context.GameId, plan.WinePrefix!, plan.Runner!.PrefixUserName);

        _logger.LogInformation("[Compat] Game {GameId}: {Reason}; prefix {Prefix}", context.GameId, plan.Reason, plan.CompatDataPath);

        if (_trace?.IsVerbose == true)
            _trace.Launch($"[Compat] {original} -> {plan.FileName} {plan.Arguments} with {string.Join(", ", plan.Environment!.Select(e => $"{e.Key}={e.Value}"))}");
    }

    /// <summary>
    /// What <see cref="Plan"/> will decide for a game's action, read from its manifest before launch: the plan when
    /// it will run a Windows program through a runner, else null. A server-attached shim that wraps the action
    /// itself means Lapis won't, so that's null too.
    /// </summary>
    public async Task<CompatibilityLaunchPlan?> PredictAsync(Guid gameId, string? installDirectory, string? actionName)
    {
        if (!IsSupported || RunnerChoice.IsNative(_settings.ResolveRunner(gameId)))
            return null;

        try
        {
            installDirectory ??= await GetInstallDirectoryAsync(gameId);

            if (string.IsNullOrWhiteSpace(installDirectory))
                return null;

            var manifest = await ManifestHelper.ReadAsync<SDK.Models.Manifest.Game>(installDirectory, gameId);
            var shims = CompatibilityResolver.GetShims(manifest);
            var playable = manifest?.Actions?
                .Where(a => a.Type is ActionType.Primary or ActionType.Secondary)
                .Where(a => CompatibilityResolver.CanRunOnCurrentRuntime(a.Platforms, shims))
                .OrderBy(a => ActionTypes.Rank(a.Type))
                .ThenBy(a => a.SortOrder)
                .ToList() ?? [];

            var action = (actionName != null ? manifest?.Actions?.FirstOrDefault(a => string.Equals(a.Name, actionName, StringComparison.OrdinalIgnoreCase)) : null)
                ?? playable.FirstOrDefault();

            if (action == null || string.IsNullOrWhiteSpace(action.Path))
                return null;

            if (shims.Any(s => s.HasCommandTemplate && CompatibilityResolver.ShouldWrap(action.Platforms, s.RedistributableId, shims)))
                return null;

            var path = ResolveFile(action.Path.ExpandEnvironmentVariables(installDirectory),
                string.IsNullOrWhiteSpace(action.WorkingDirectory) ? installDirectory : action.WorkingDirectory.ExpandEnvironmentVariables(installDirectory),
                installDirectory);

            var plan = CompatibilityLaunchPlanner.Plan(new CompatibilityLaunchRequest(
                gameId, path ?? action.Path, "", ExecutableKindDetector.Detect(path), _settings.ResolveRunner(gameId), GetRunners(),
                _settings.GetDefaults(), _settings.GetPrefixRoot(), SteamClientInstallPath));

            return plan.Wrap ? plan : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Compat] Couldn't predict how game {GameId} runs", gameId);
            return null;
        }
    }

    /// <summary>
    /// Why some of a game's actions don't show on this machine, for Manage → Lapis Runtime: the launcher's
    /// action list (<c>GameClient</c>) drops actions marked for another platform unless the server attaches a shim,
    /// so a Windows-only action never reaches Lapis's own wrapping. Null when nothing is hidden or the game isn't
    /// installed.
    /// </summary>
    public async Task<string?> GetHiddenActionsNoticeAsync(Guid gameId)
    {
        if (!IsSupported)
            return null;

        try
        {
            var installDirectory = await GetInstallDirectoryAsync(gameId);

            if (string.IsNullOrWhiteSpace(installDirectory))
                return null;

            return HiddenActionsNotice(await ManifestHelper.ReadAsync<SDK.Models.Manifest.Game>(installDirectory, gameId));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Compat] Couldn't check game {GameId}'s actions", gameId);
            return null;
        }
    }

    /// <summary>The notice for a manifest's playable actions that this OS hides; null when none are hidden.</summary>
    public static string? HiddenActionsNotice(SDK.Models.Manifest.Game? manifest)
    {
        var actions = manifest?.Actions?.Where(a => a.Type is ActionType.Primary or ActionType.Secondary).ToList() ?? [];

        if (actions.Count == 0)
            return null;

        var shims = CompatibilityResolver.GetShims(manifest!);
        var hidden = actions.Where(a => !CompatibilityResolver.CanRunOnCurrentRuntime(a.Platforms, shims)).ToList();

        if (hidden.Count == 0)
            return null;

        var names = string.Join(", ", hidden.Select(a => string.IsNullOrWhiteSpace(a.Name) ? "unnamed" : $"'{a.Name}'"));
        var fix = "To run a Windows program through Proton, umu-run or Wine here, an administrator can clear the action's platforms on the server; Lapis wraps Windows programs itself.";

        return hidden.Count == actions.Count
            ? $"This launcher hides every action of this game ({names}): they're marked for another platform, so it can't be played here. {fix}"
            : $"This launcher hides {names}: marked for another platform. {fix}";
    }

    private async Task<(string WinePrefix, string UserName)?> ResolveSavePrefixAsync(Guid gameId)
        => await PredictAsync(gameId, null, null) is { Runner: { } runner } plan ? (plan.WinePrefix!, runner.PrefixUserName) : null;

    /// <summary>
    /// The game's Steam AppID: its manifest's Steam external id, else <c>SteamAppId</c> / <c>STEAM_APPID</c> /
    /// <c>LAPIS_STEAM_APP_ID</c> from its Bridge Profile's variables, else gbe_fork's <c>steam_appid.txt</c> beside
    /// the program or in its <c>steam_settings</c>.
    /// </summary>
    public static string? FindAppId(SDK.Models.Manifest.Game? manifest, string? programPath, IDictionary<string, string?>? environment)
    {
        var external = manifest?.ExternalIds?.FirstOrDefault(e => string.Equals(e.Provider, "Steam", StringComparison.OrdinalIgnoreCase))?.ExternalId?.Trim();

        if (IsAppId(external))
            return external;

        if (environment != null)
        {
            foreach (var name in new[] { "LAPIS_STEAM_APP_ID", "SteamAppId", "STEAM_APPID", "SteamGameId" })
            {
                if (environment.TryGetValue(name, out var value) && IsAppId(value?.Trim()))
                    return value!.Trim();
            }
        }

        var folder = string.IsNullOrWhiteSpace(programPath) ? null : Path.GetDirectoryName(programPath);

        if (folder == null)
            return null;

        foreach (var file in new[] { Path.Combine(folder, "steam_appid.txt"), Path.Combine(folder, "steam_settings", "steam_appid.txt") })
        {
            try
            {
                if (File.Exists(file) && File.ReadAllText(file).Trim() is var text && IsAppId(text))
                    return text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private static bool IsAppId(string? value) => !string.IsNullOrEmpty(value) && value.Length <= 10 && value.All(char.IsAsciiDigit) && value != "0";

    /// <summary>A start file as a full path: rooted, else in the working folder, else the install folder; null when it isn't a file.</summary>
    public static string? ResolveFile(string? fileName, string? workingDirectory, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        fileName = fileName.Trim().Trim('"');

        if (Path.IsPathRooted(fileName))
            return fileName;

        foreach (var folder in new[] { workingDirectory, installDirectory })
        {
            if (string.IsNullOrWhiteSpace(folder))
                continue;

            var candidate = Path.GetFullPath(Path.Combine(folder, fileName));

            if (File.Exists(candidate))
                return candidate;
        }

        return fileName;
    }

    /// <summary>Opens the game's prefix (<c>{PrefixRoot}/{gameId}/pfx</c>, created if needed) in the file manager.</summary>
    public string OpenPrefix(Guid gameId)
    {
        var compatData = GetCompatDataPath(gameId);
        var winePrefix = CompatibilityLaunchPlanner.WinePrefixFor(compatData);
        var target = Directory.Exists(winePrefix) ? winePrefix : compatData;

        Directory.CreateDirectory(target);
        Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { target }, UseShellExecute = false })?.Dispose();

        return target;
    }

    /// <summary>Runs <c>winecfg</c> in the game's prefix through its runner (Auto's when it's set to Native).</summary>
    public string RunWinecfg(Guid gameId)
    {
        var runner = GetGameRunner(gameId, out _) ?? CompatibilityRuntimeScanner.Auto(GetRunners())
            ?? throw new InvalidOperationException("No Proton, umu-run or Wine was found.");

        var compatData = GetCompatDataPath(gameId);
        Directory.CreateDirectory(compatData);

        var (fileName, arguments) = CompatibilityLaunchPlanner.BuildCommand(runner, "winecfg", null, protonVerb: "run");
        var startInfo = new ProcessStartInfo(fileName, arguments) { UseShellExecute = false };

        PrefixSaveEnvironment.RemoveFrom(startInfo.Environment);

        foreach (var (name, value) in CompatibilityLaunchPlanner.BuildEnvironment(runner, compatData, SteamClientInstallPath, null, _settings.GetDefaults(), null))
            startInfo.Environment[name] = value;

        Process.Start(startInfo)?.Dispose();

        _logger.LogInformation("[Compat] winecfg for game {GameId} through {Runner}", gameId, runner.Label);

        return runner.Label;
    }

    /// <summary>Deletes the game's prefix (and everything in it, saves included). Refused while the game runs.</summary>
    public void ResetPrefix(Guid gameId)
    {
        if (_services.GetService<LiveSessionStore>()?.Get(gameId) != null)
            throw new InvalidOperationException("The game is running. Close it first.");

        var compatData = GetCompatDataPath(gameId);
        var root = Path.GetFullPath(_settings.GetPrefixRoot()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        // Never anything outside the prefix root, whatever the settings say
        if (!Path.GetFullPath(compatData).StartsWith(root, StringComparison.Ordinal))
            throw new InvalidOperationException($"{compatData} isn't inside the prefix root.");

        if (Directory.Exists(compatData))
            Directory.Delete(compatData, recursive: true);

        if (SaveEnvironment.ActiveGame == gameId)
            SaveEnvironment.Clear();

        _logger.LogInformation("[Compat] Reset game {GameId}'s prefix ({Prefix})", gameId, compatData);
    }

    private async Task<string?> GetInstallDirectoryAsync(Guid gameId)
    {
        try
        {
            using var scope = _services.CreateScope();
            var games = scope.ServiceProvider.GetService<LANCommander.Launcher.Services.GameService>();

            if (games == null)
                return null;

            var game = await games.GetAsync(gameId);

            return game is { Installed: true } ? game.InstallDirectory : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Compat] Couldn't find where game {GameId} is installed", gameId);
            return null;
        }
    }
}
