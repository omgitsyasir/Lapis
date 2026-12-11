using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Custom.Sources;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Transfers;

/// <summary>What a depot transfer keeps in <see cref="TransferJob.DriverState"/> so a resume needs nothing else.</summary>
public sealed record DepotJobState(ExternalTool Tool, int AppId, string InstallRoot, int? ExitCode = null);

/// <summary>
/// The depot acquisition driver: runs the external tool the player chose (Settings → Sources) for a Steam game
/// and reports its output and progress. It only delivers files into <see cref="TransferJob.Destination"/>:
/// the record, the post-acquisition steps and the state changes are the <see cref="TransferManager"/>'s.
/// (It moves to <c>Lapis.Launcher.Drivers.Depot</c> with the tool types in Phase 3.)
/// </summary>
public sealed class DepotAcquisitionDriver(ExternalToolStore tools, ILogger<DepotAcquisitionDriver>? logger = null) : IAcquisitionDriver
{
    public const string DriverKey = "depot";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Key => DriverKey;

    public string DisplayName => "Depot tool";

    public GameSourceKind SourceKind => GameSourceKind.Depot;

    /// <summary>One line of a running tool's output: the job it belongs to and the line (for a card's log).</summary>
    public event Action<Guid, string>? Output;

    /// <summary>The request that has the manager run <paramref name="tool"/> for <paramref name="context"/>'s game.</summary>
    public static TransferRequest RequestFor(ExternalTool tool, ExternalToolContext context, Guid? jobId = null)
        => new(
            CatalogKey.ForSteam(context.AppId),
            context.Title,
            $"{DriverKey}.{tool.Id:N}",
            context.InstallDir,
            TransferKind.Depot,
            tool.Name,
            DriverState: JsonSerializer.Serialize(new DepotJobState(tool, context.AppId, context.InstallRoot), Json),
            JobId: jobId);

    public static DepotJobState? StateOf(TransferJob job)
    {
        try
        {
            return job.DriverState == null ? null : JsonSerializer.Deserialize<DepotJobState>(job.DriverState, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<bool> CanAcquireAsync(GameEntity game, CancellationToken cancellationToken = default)
        => Task.FromResult(game.CatalogKey.TryGetSteamAppId(out _) && tools.Available().Count > 0);

    public async Task<TransferJob> AcquireAsync(TransferJob job, ITransferProgress progress, CancellationToken cancellationToken)
    {
        if (StateOf(job) is not { } state)
            return job with { Status = TransferStatus.Failed, Error = new TransferError("depot.state", "The transfer has no tool recorded.", Retryable: false) };

        // The tool as it's set up now, else the copy the job kept
        var tool = tools.List().FirstOrDefault(t => t.Id == state.Tool.Id) ?? state.Tool;

        if (tool.Problem() is { } problem)
            return job with { Status = TransferStatus.Failed, Error = new TransferError("tool.invalid", problem, Retryable: true, Action: "Fix the tool in Settings → Sources, then retry.") };

        var context = new ExternalToolContext(state.AppId, job.Title, state.InstallRoot);
        Process? process = null;
        var lastLine = "";

        try
        {
            System.IO.Directory.CreateDirectory(context.InstallRoot);

            if (string.IsNullOrWhiteSpace(tool.WorkingDirectory))
                System.IO.Directory.CreateDirectory(context.InstallDir);

            process = new Process { StartInfo = ExternalToolRunner.StartInfo(tool, context), EnableRaisingEvents = true };

            var lines = new List<string>();
            double? percent = null;

            void OnLine(string? data)
            {
                if (data == null)
                    return;

                lock (lines)
                {
                    lines.Add(data);

                    if (!string.IsNullOrWhiteSpace(data))
                        lastLine = data.Trim();

                    if (ExternalToolRunner.ReadProgress(data) is { } value)
                        percent = value;

                    if (lines.Count > ExternalToolRun.MaxLogLines)
                        lines.RemoveAt(0);
                }

                Output?.Invoke(job.Id, data);
                progress.Log(data);

                if (percent is { } p)
                    progress.Report(job with { Progress = p / 100, LogTail = lines.TakeLast(50).ToList() });
            }

            process.OutputDataReceived += (_, e) => OnLine(e.Data);
            process.ErrorDataReceived += (_, e) => OnLine(e.Data);

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            logger?.LogInformation("[Transfers] Started {Tool} for {Title} ({AppId})", tool.Name, job.Title, state.AppId);

            using (cancellationToken.Register(() => Kill(process)))
                await process.WaitForExitAsync(CancellationToken.None);

            var code = process.ExitCode;
            var finished = job with
            {
                DriverState = JsonSerializer.Serialize(state with { ExitCode = code }, Json),
                LogTail = lines.TakeLast(50).ToList(),
            };

            if (cancellationToken.IsCancellationRequested)
                return finished with { Status = TransferStatus.Cancelled };

            return code == 0
                ? finished with { Status = TransferStatus.Completed, Progress = 1 }
                : finished with
                {
                    Status = TransferStatus.Failed,
                    Error = new TransferError("tool.exit",
                        string.IsNullOrWhiteSpace(lastLine) ? $"{tool.Name} failed (exit {code})." : $"{tool.Name} failed (exit {code}): {lastLine}",
                        Retryable: true,
                        Action: "Check the tool's output, then retry."),
                };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "[Transfers] {Tool} couldn't run", tool.Name);

            return job with
            {
                Status = TransferStatus.Failed,
                Error = new TransferError("tool.start", $"{tool.Name} couldn't start: {ex.Message}", Retryable: true, Action: "Check the tool's command in Settings → Sources."),
            };
        }
        finally
        {
            process?.Dispose();
        }
    }

    private void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Transfers] A tool couldn't be stopped");
        }
    }
}
