using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Bridges.Transports;
using LANCommander.Launcher.Custom.Developer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>What a one-shot scan found.</summary>
public sealed record BridgeScanResult(bool HasProfile, int FileWatches, int FilesRead, int UnlocksFound, int Queued, IReadOnlyList<string> MissingPaths)
{
    public static readonly BridgeScanResult NoProfile = new(false, 0, 0, 0, 0, []);

    public string Summary => !HasProfile
        ? "No bridge profile for this game."
        : FileWatches == 0
            ? "The bridge profile doesn't watch a file; nothing to scan."
            : FilesRead == 0
                ? $"No achievement file found ({string.Join(", ", MissingPaths)})."
                : $"Scanned {FilesRead} file{(FilesRead == 1 ? "" : "s")}: {UnlocksFound} earned, {Queued} new.";
}

/// <summary>How a game's bridge stands, for the developer status pill.</summary>
public sealed record BridgeStatus(BridgeTransportMode? Transport, string State, bool IsProblem)
{
    public string Text => Transport is { } transport ? $"Bridge: {transport} ({State})" : $"Bridge: {State}";
}

/// <summary>
/// Reads a game's <see cref="BridgeTransportMode.FileWatch"/> files once, outside a play session, so
/// achievements earned while Lapis wasn't watching (another launcher, an older build, a file copied in)
/// are backfilled; and works out the game's bridge status. Used by the Achievements tab's Refresh, Force
/// Full Resync, and the developer status pill.
/// </summary>
public sealed class BridgeScanner(
    IServiceProvider services,
    BridgeProfileStore profiles,
    BridgeRuntime runtime,
    LapisUserContext user,
    ILogger<BridgeScanner> logger,
    LapisDevTrace? trace = null)
{
    private static readonly string FileWatchKey = TransportBridge.KeyFor(BridgeTransportMode.FileWatch);

    /// <summary>
    /// Scans every file the game's profile watches and reports what's earned to <see cref="AchievementService"/>
    /// (without toasts). <paramref name="force"/> queues unlocks the launcher already has too.
    /// </summary>
    public async Task<BridgeScanResult> ScanAsync(Guid gameId, bool force, CancellationToken cancellationToken = default)
    {
        var resolved = await profiles.ResolveAsync(gameId, refresh: true, cancellationToken);

        if (resolved == null)
        {
            trace?.Bridge($"Scan of game {gameId}: no bridge profile");
            return BridgeScanResult.NoProfile;
        }

        var installDirectory = await GetInstallDirectoryAsync(gameId);
        var placeholders = new BridgePlaceholders(gameId, await user.GetUserIdAsync(), installDirectory);
        var watches = FileWatches(resolved.Profile);

        trace?.Bridge($"Scan of game {gameId}: {watches.Count} file watch{(watches.Count == 1 ? "" : "es")}, install folder {installDirectory ?? "unknown"}");

        var unlocks = new List<BridgeAchievementUnlock>();
        var progress = new List<BridgeAchievementProgress>();
        var missing = new List<string>();
        var filesRead = 0;

        foreach (var settings in watches)
        {
            var endpoint = BridgeRuntime.EndpointFor(resolved.Profile, settings);

            if (string.IsNullOrWhiteSpace(endpoint))
            {
                trace?.Bridge("File watch skipped: no endpoint path");
                continue;
            }

            var path = placeholders.Resolve(endpoint);
            var mappings = BridgeRuntime.MappingsFor(resolved.Profile, settings);
            List<string> files;

            try
            {
                files = new FileWatchBridge.WatchPattern(path).FindExisting().ToList();
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                trace?.Bridge($"File watch skipped: '{path}' isn't a usable path ({ex.Message})");
                missing.Add(path);
                continue;
            }

            if (files.Count == 0)
            {
                trace?.Bridge($"File not found: {path}");
                missing.Add(path);
                continue;
            }

            foreach (var file in files)
            {
                string text;

                try
                {
                    await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    text = await reader.ReadToEndAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    trace?.Bridge($"Couldn't read {file}: {ex.Message}");
                    continue;
                }

                filesRead++;

                if (trace?.IsVerbose == true)
                    trace.Bridge($"Scanned {file} ({BridgePayloadMapper.DescribeFormat(text, mappings)}): {LapisDevTrace.Clip(text)}");

                try
                {
                    unlocks.AddRange(BridgePayloadMapper.MapAchievementUnlocks(text, mappings,
                        trace: trace?.IsVerbose == true ? m => trace.Bridge($"{Path.GetFileName(file)}: {m}") : null));
                    progress.AddRange(BridgePayloadMapper.MapAchievementProgress(text, mappings,
                        trace: trace?.IsVerbose == true ? m => trace.Bridge($"{Path.GetFileName(file)}: {m}") : null));
                }
                catch (FormatException ex)
                {
                    logger.LogDebug(ex, "Couldn't read achievements from {File}", file);
                    trace?.Bridge($"Parse error in {file}: {ex.Message}");
                }
            }
        }

        var queued = 0;

        if (services.GetService<AchievementService>() is { } achievements)
        {
            if (progress.Count > 0)
                await achievements.ReportProgressAsync(gameId, progress, announce: false);

            if (unlocks.Count > 0)
                queued = await achievements.ReportUnlocksAsync(gameId, unlocks, announce: false, force);
        }

        var result = new BridgeScanResult(true, watches.Count, filesRead, unlocks.Select(u => u.ApiName).Distinct().Count(), queued, missing);

        logger.LogInformation("Scanned game {GameId}'s achievement files: {Summary}", gameId, result.Summary);

        return result;
    }

    /// <summary>
    /// Refresh (or, with <paramref name="force"/>, Force Full Resync): forgets the cached list when forced,
    /// scans the watched files, sends what's queued and reloads the list from the server.
    /// </summary>
    public async Task<(BridgeScanResult Scan, LANCommander.Custom.Contracts.Achievements.GameAchievementsResponse? List)> ResyncAsync(
        Guid gameId, bool force, CancellationToken cancellationToken = default)
    {
        var achievements = services.GetService<AchievementService>();

        trace?.Sync($"{(force ? "Force full resync" : "Refresh")} of game {gameId}");

        if (force && achievements != null)
            await achievements.ForgetCacheAsync(gameId);

        var scan = await ScanAsync(gameId, force, cancellationToken);
        var list = achievements != null ? await achievements.SyncAndReloadAsync(gameId, cancellationToken) : null;

        logger.LogInformation("{Kind} of game {GameId}: {Summary}", force ? "Force full resync" : "Refresh", gameId, scan.Summary);

        return (scan, list);
    }

    /// <summary>The game's bridge state, from its running bridges or, when it isn't running, its cached profile.</summary>
    public async Task<BridgeStatus> GetStatusAsync(Guid gameId, string? installDirectory, CancellationToken cancellationToken = default)
    {
        if (runtime.GetRunState(gameId) is { } run)
        {
            var transport = run.Profile.Profile.Transport;
            var key = TransportBridge.KeyFor(transport);

            if (!run.Endpoints.TryGetValue(key, out var endpoint))
                return new BridgeStatus(transport, "Not started", true);

            if (transport == BridgeTransportMode.FileWatch)
                return FileExists(endpoint) ? new BridgeStatus(transport, "Watching", false) : new BridgeStatus(transport, "Path not found", true);

            return new BridgeStatus(transport, "Ready", false);
        }

        var resolved = await profiles.ResolveAsync(gameId, refresh: false, cancellationToken);

        if (resolved == null)
            return new BridgeStatus(null, "No profile", false);

        var profile = resolved.Profile;

        if (profile.Transport == BridgeTransportMode.FileWatch)
        {
            var settings = profile.Bridges.FirstOrDefault(b => b.Bridge == FileWatchKey)?.Settings ?? new JsonObject();
            var endpoint = BridgeRuntime.EndpointFor(profile, settings);
            var path = new BridgePlaceholders(gameId, await user.GetUserIdAsync(), installDirectory).Resolve(endpoint ?? "");

            return FileExists(path) ? new BridgeStatus(profile.Transport, "Ready", false) : new BridgeStatus(profile.Transport, "Path not found", true);
        }

        return new BridgeStatus(profile.Transport, "Idle", false);
    }

    /// <summary>The settings of each file watch the profile runs: its transport, and any extra entries.</summary>
    private static List<JsonObject> FileWatches(BridgeProfileDocument profile)
    {
        var watches = profile.Bridges
            .Where(b => b.Bridge == FileWatchKey)
            .Select(b => b.Settings ?? new JsonObject())
            .ToList();

        if (profile.Transport == BridgeTransportMode.FileWatch && watches.Count == 0)
            watches.Add(new JsonObject());

        // A FileWatch entry under another transport only runs with its own endpoint; the profile's is the transport's
        if (profile.Transport != BridgeTransportMode.FileWatch)
            watches.RemoveAll(s => s["endpoint"] is not JsonValue value || !value.TryGetValue<string>(out var own) || string.IsNullOrWhiteSpace(own));

        return watches;
    }

    private static bool FileExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            return new FileWatchBridge.WatchPattern(path).FindExisting().Any();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    /// <summary>Where the game is installed on this computer, from the launcher's library; null when it isn't.</summary>
    private async Task<string?> GetInstallDirectoryAsync(Guid gameId)
    {
        try
        {
            using var scope = services.CreateScope();
            var games = scope.ServiceProvider.GetService<LANCommander.Launcher.Services.GameService>();

            if (games == null)
                return null;

            var game = await games.GetAsync(gameId);

            return game is { Installed: true } ? game.InstallDirectory : null;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Couldn't find where game {GameId} is installed", gameId);
            return null;
        }
    }
}
