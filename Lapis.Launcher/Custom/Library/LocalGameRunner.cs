using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Launching;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Lapis.SDK.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ManifestAction = Lapis.SDK.Models.Manifest.Action;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Custom.Library;

/// <param name="Record">The game.</param>
/// <param name="Folder">Its base layer's folder, where it runs.</param>
/// <param name="Actions">What can be run, primary first.</param>
public sealed record LocalGameLaunch(GameRecord Record, string Folder, ManifestGame Manifest, LocalManifestSource Source, IReadOnlyList<ManifestAction> Actions);

/// <summary>
/// Runs a game from its record alone, server or not: the base layer's folder, with a manifest at
/// <c>.lancommander/{recordId}/Manifest.yml</c> (<see cref="LocalGameManifest"/>; written once, then kept, so the
/// player can edit it), through <c>GameClient.RunAsync</c> with the record id as the game id, so the SDK's
/// launch flow, plugin events, bridges and running state all apply, but without the connected server's saves
/// (<c>syncServerSaves: false</c>). Play time goes into <c>records.db</c>'s <c>LocalPlaySessions</c>, never
/// <c>LANCommander.db</c>.
/// </summary>
public sealed class LocalGameRunner(
    GameRecordStore store,
    GameClient games,
    LapisDevice device,
    ILogger<LocalGameRunner>? logger = null,
    GameLauncher? launcher = null)
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>For tests: runs the game in place of <c>GameClient.RunAsync</c> (folder, record id, action, last run).</summary>
    internal Func<string, Guid, ManifestAction, DateTime?, Task>? RunGameOverride { get; init; }

    /// <summary>
    /// What it takes to run the record: null when there's no such record. Throws
    /// <see cref="InvalidOperationException"/> with a message for the player when it can't be run.
    /// </summary>
    public async Task<LocalGameLaunch?> PrepareAsync(Guid recordId, RuntimePlatform? platform = null, CancellationToken cancellationToken = default)
    {
        var record = await store.GetAsync(recordId, cancellationToken);

        if (record == null)
            return null;

        if (record.BaseLayer?.RootPath is not { Length: > 0 } folder)
            throw new InvalidOperationException($"{record.Title} isn't installed on this computer.");

        if (!Directory.Exists(folder))
            throw new InvalidOperationException($"{record.Title}'s folder isn't there any more: {folder}");

        var built = LocalGameManifest.Build(record, folder, platform ?? LocalGameManifest.CurrentPlatform)
                    ?? throw new InvalidOperationException($"Nothing in {folder} can be run. Add a launch action to its manifest, or a lapis_manifest.json.");

        var (manifest, source) = built;
        var target = platform ?? LocalGameManifest.CurrentPlatform;

        var actions = (manifest.Actions ?? new List<ManifestAction>())
            .Where(a => LocalGameManifest.RunsOn(a.Platforms, target))
            .OrderBy(a => ActionTypes.Rank(a.Type))
            .ThenBy(a => a.SortOrder)
            .ToList();

        if (actions.Count == 0)
            throw new InvalidOperationException($"{record.Title} has no launch action for {target}.");

        if (source != LocalManifestSource.Existing)
        {
            await ManifestHelper.WriteAsync(manifest, folder);
            _logger.LogInformation("[Launch] Wrote a launch manifest for {Title} from {Source} ({Count} actions)", record.Title, source, actions.Count);
        }

        return new LocalGameLaunch(record, folder, manifest, source, actions);
    }

    /// <summary>Runs <paramref name="action"/> and waits for the game to exit, recording the play session.</summary>
    public async Task RunAsync(LocalGameLaunch launch, ManifestAction action, CancellationToken cancellationToken = default)
    {
        if (launcher != null && RunGameOverride == null)
        {
            await RunThroughLauncherAsync(launcher, launch, action, cancellationToken);
            return;
        }

        var recordId = launch.Record.Id;
        var sessions = await store.ListLocalPlaySessionsAsync(recordId, cancellationToken);
        var lastRun = sessions.Where(s => s.EndedOn != null).Select(s => s.EndedOn).Max();

        Guid? session = null;

        try
        {
            session = await store.StartLocalPlaySessionAsync(recordId, device.DeviceId.ToString("D"), cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            // Play time is a record; the game still runs
            _logger.LogWarning(ex, "[Launch] {Title}'s play session couldn't be started", launch.Record.Title);
        }

        try
        {
            _logger.LogInformation("[Launch] Running {Action} for {Title} from {Folder}", action.Name, launch.Record.Title, launch.Folder);

            if (RunGameOverride != null)
                await RunGameOverride(launch.Folder, recordId, action, lastRun);
            else
                await games.RunAsync(launch.Folder, recordId, action, lastRun, syncServerSaves: false);
        }
        finally
        {
            if (session is { } id)
            {
                try
                {
                    await store.EndLocalPlaySessionAsync(id, cancellationToken: CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Launch] {Title}'s play session couldn't be ended", launch.Record.Title);
                }
            }
        }
    }

    /// <summary>
    /// The local launch engine (<see cref="GameLauncher"/>): state and folder checks, the overlay safety guard,
    /// execute bits, play time and save lineage in records.db, then the SDK's launch flow as the runner.
    /// </summary>
    private async Task RunThroughLauncherAsync(GameLauncher gameLauncher, LocalGameLaunch launch, ManifestAction action, CancellationToken cancellationToken)
    {
        var runner = new SdkGameRunner(games, action);

        var request = new LaunchRequest(launch.Record.Id)
        {
            ActionName = action.Name,
            DeviceId = device.DeviceId.ToString("D"),
            ExecutablePath = ProgramOf(launch.Folder, action),

            // The Play button is Configure & Play for a game that still needs setting up
            ConfigureFirst = true,
        };

        var result = await gameLauncher.LaunchAsync(request, runner, cancellationToken);

        // Setup that needs the player (no overlay provider, a protected title, an overlay to confirm): play as it is,
        // never with an overlay the guard wouldn't allow
        if (!result.Started && result.Block is { Kind: LaunchBlockKind.NeedsSetup } needs)
        {
            _logger.LogInformation("[Launch] {Title} plays without an overlay: {Reason}", launch.Record.Title, needs.Message);
            result = await gameLauncher.LaunchAsync(request with { ConfigureFirst = false, PlayWithoutOverlay = true }, runner, cancellationToken);
        }

        foreach (var warning in result.Warnings)
            _logger.LogInformation("[Launch] {Title}: {Warning}", launch.Record.Title, warning);

        if (!result.Started)
            throw new InvalidOperationException(result.Error ?? result.Block?.Message ?? $"{launch.Record.Title} couldn't be started.");

        if (result.Error is { } error && error != "Cancelled.")
            throw new InvalidOperationException(error);
    }

    /// <summary>The action's program when it is a file in the game's folder, else null (the launcher then finds one).</summary>
    private static string? ProgramOf(string folder, ManifestAction action)
    {
        if (string.IsNullOrWhiteSpace(action.Path))
            return null;

        var relative = System.Text.RegularExpressions.Regex.Replace(action.Path, @"\{installdir\}", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .TrimStart('\\', '/')
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

        return relative.Length > 0 && File.Exists(Path.Combine(folder, relative)) ? relative : null;
    }

    private sealed class SdkGameRunner(GameClient games, ManifestAction action) : IGameRunner
    {
        public async Task<GameRunResult> RunAsync(LaunchPlan plan, DateTime? lastRunEnded, CancellationToken cancellationToken)
        {
            await games.RunAsync(plan.Folder, plan.Game.Id, action, lastRunEnded, syncServerSaves: false);
            return new GameRunResult();
        }
    }
}
