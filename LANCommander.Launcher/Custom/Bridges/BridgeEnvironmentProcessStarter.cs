using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// Wraps whichever <see cref="IGameProcessStarter"/> the launcher has (the Interposer's on Windows, none
/// elsewhere) and sets the game's Bridge Profile environment variables on its start info first, so they
/// reach the game whether the inner starter launches it or declines and the SDK does. This is how the
/// profile's <c>LAPIS_*</c> variables get in without touching <c>GameClient.RunAsync</c>.
/// </summary>
public sealed class BridgeEnvironmentProcessStarter(
    IGameProcessStarter? inner,
    BridgeRuntime runtime,
    ILogger<BridgeEnvironmentProcessStarter> logger,
    LapisDevTrace? trace = null) : IGameProcessStarter
{
    public Task<StartedGameProcess> StartAsync(GameProcessStartContext context, CancellationToken cancellationToken)
    {
        try
        {
            Apply(context);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't set the bridge environment for game {GameId}; starting it without", context.GameId);
        }

        return inner?.StartAsync(context, cancellationToken) ?? Task.FromResult<StartedGameProcess>(null!);
    }

    private void Apply(GameProcessStartContext context)
    {
        var environment = runtime.GetEnvironment(context.GameId);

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
