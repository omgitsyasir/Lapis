using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Custom.Compatibility;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.Launcher.Custom.Identity;
using LANCommander.Launcher.Custom.Overlay;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// Wraps whichever <see cref="IGameProcessStarter"/> the launcher has (the Interposer's on Windows, none
/// elsewhere) and sets the game's Bridge Profile environment variables on its start info first, so they
/// reach the game whether the inner starter launches it or declines and the SDK does. This is how the
/// profile's <c>LAPIS_*</c> variables get in without touching <c>GameClient.RunAsync</c>. Every game also
/// gets the player's identity (<c>LAPIS_PLAYER_NAME</c>, <c>LAPIS_STEAM_ID</c>,
/// <c>LAPIS_SUPPRESS_EMULATOR_OVERLAY</c>) and its runtime settings (<c>LAPIS_PRIMARY_CONTROLLER</c>,
/// <c>LAPIS_ISOLATE_CONTROLLER</c>, <c>LAPIS_UNLOCK_ALL_DLC</c>), profile or not; those win over a profile's
/// variables of the same name. On Linux it then hands the start info to <see cref="LapisCompatibility"/>, which
/// rewrites a Windows program's launch to go through Proton, umu-run or Wine in its own prefix (keeping every
/// variable set here), and starts the Wine pipe relays the game's bridges asked for.
/// </summary>
public sealed class BridgeEnvironmentProcessStarter(
    IGameProcessStarter? inner,
    BridgeRuntime runtime,
    ILogger<BridgeEnvironmentProcessStarter> logger,
    LapisDevTrace? trace = null,
    LapisPlayerIdentity? identity = null,
    LapisRuntimeOverrides? runtimeOverrides = null,
    LapisCompatibility? compatibility = null) : IGameProcessStarter
{
    public async Task<StartedGameProcess> StartAsync(GameProcessStartContext context, CancellationToken cancellationToken)
    {
        try
        {
            Apply(context, await GetEnvironmentAsync(context, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Couldn't set the bridge environment for game {GameId}; starting it without", context.GameId);
        }

        // Linux: a Windows program goes through Proton, umu-run or Wine in its own prefix, bridge variables kept
        if (compatibility != null && LapisCompatibility.IsSupported)
        {
            try
            {
                var relays = runtime.GetPipeRelays(context.GameId);
                var plan = compatibility.Plan(context, relaysPipes: relays.Count > 0);

                compatibility.Apply(context, plan);

                if (plan.Wrap)
                    StartPipeRelays(context, plan, relays);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[Compat] Couldn't wrap game {GameId} in its compatibility runner; starting it as it is", context.GameId);
            }
        }

        return inner != null ? await inner.StartAsync(context, cancellationToken) : null!;
    }

    /// <summary>One relay per named pipe the game's bridges turned into Unix sockets, stopped with the game's bridges.</summary>
    private void StartPipeRelays(GameProcessStartContext context, CompatibilityLaunchPlan plan, IReadOnlyList<(string PipeName, string SocketPath)> relays)
    {
        foreach (var (pipeName, socketPath) in relays)
        {
            if (WinePipeRelayProcess.Start(plan, pipeName, socketPath, context.StartInfo.Environment, logger) is not { } relay)
                continue;

            if (!runtime.Attach(context.GameId, relay))
                _ = relay.DisposeAsync().AsTask();

            trace?.Launch($"[Compat] Relaying {WineBridgeProfile.PipePath(pipeName)} inside Wine to {socketPath}");
        }
    }

    /// <summary>The profile's variables with the player's identity and the game's runtime settings over them.</summary>
    internal async Task<IReadOnlyDictionary<string, string>> GetEnvironmentAsync(GameProcessStartContext context, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string>(runtime.GetEnvironment(context.GameId), StringComparer.Ordinal);

        if (runtimeOverrides != null)
        {
            try
            {
                foreach (var (name, value) in runtimeOverrides.GetEnvironment(context.GameId))
                    environment[name] = value;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't read the runtime settings for game {GameId}; starting it without", context.GameId);
            }
        }

        if (identity == null)
            return environment;

        try
        {
            foreach (var (name, value) in await identity.GetEnvironmentAsync(cancellationToken))
                environment[name] = value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Couldn't read the player identity for game {GameId}; starting it without", context.GameId);
        }

        return environment;
    }

    private void Apply(GameProcessStartContext context, IReadOnlyDictionary<string, string> environment)
    {
        if (environment.Count == 0)
        {
            trace?.Launch($"Starting {context.StartInfo.FileName} for game {context.GameId}: no bridge environment to inject");
            return;
        }

        var startInfo = context.StartInfo;

        // The shell can't pass an environment; only switch away from it for something CreateProcess/exec can run
        if (startInfo.UseShellExecute)
        {
            if (!CanRunWithoutShell(startInfo.FileName))
            {
                logger.LogWarning("Game {GameId} starts {File} through the shell, which can't take environment variables; bridge variables not set",
                    context.GameId, startInfo.FileName);
                trace?.Launch($"Starting {startInfo.FileName} through the shell: bridge environment NOT injected");
                return;
            }

            startInfo.UseShellExecute = false;
        }

        foreach (var (name, value) in environment)
            startInfo.Environment[name] = value;

        logger.LogDebug("Set {Count} bridge environment variables for game {GameId}", environment.Count, context.GameId);

        if (trace?.IsVerbose == true)
            trace.Launch($"Starting {startInfo.FileName} {startInfo.Arguments} with injected {string.Join(", ", environment.Select(e => $"{e.Key}={e.Value}"))}");
    }

    internal static bool CanRunWithoutShell(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        if (!OperatingSystem.IsWindows())
            return true;

        return Path.GetExtension(fileName).ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd";
    }
}
