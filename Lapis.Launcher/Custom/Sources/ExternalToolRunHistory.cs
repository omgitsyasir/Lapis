using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Sources;

/// <summary>A run as the history keeps it: the tool as it was, the game, how far it got and the end of its output.</summary>
public sealed record ExternalToolRunRecord
{
    public Guid Id { get; init; }
    public ExternalTool Tool { get; init; } = new();
    public int AppId { get; init; }
    public string Title { get; init; } = "";
    public string InstallRoot { get; init; } = "";
    public DateTime StartedAt { get; init; }
    public ExternalToolRunStatus Status { get; init; }
    public int? ExitCode { get; init; }
    public double? Progress { get; init; }
    public string? LastLine { get; init; }
    public bool AddedToLibrary { get; init; }
    public IReadOnlyList<string> Log { get; init; } = [];

    public static ExternalToolRunRecord From(ExternalToolRun run) => new()
    {
        Id = run.Id,
        Tool = run.Tool,
        AppId = run.Context.AppId,
        Title = run.Context.Title,
        InstallRoot = run.Context.InstallRoot,
        StartedAt = run.StartedAt,
        Status = run.Status,
        ExitCode = run.ExitCode,
        Progress = run.Progress,
        LastLine = run.LastLine,
        AddedToLibrary = run.AddedToLibrary,
        Log = run.Log.TakeLast(ExternalToolRunHistory.KeptLogLines).ToList(),
    };
}

/// <summary>
/// The external tool runs Downloads shows, kept as <see cref="TransferKind.ToolRun"/> transfer jobs in records.db
/// (newest first, at most <see cref="MaxRuns"/>) so they outlive the launcher: a run still going when it closed comes
/// back interrupted. The tool as it ran, the game and the run's details are the job's driver state. Runs kept by
/// older launchers (<c>sources:runs</c> in the key/value table) are moved over on first load.
/// </summary>
public sealed class ExternalToolRunHistory(ITransferJobStore jobs, LapisStore? legacy = null, ILogger<ExternalToolRunHistory>? logger = null)
{
    /// <summary>Where older launchers kept the runs (a key/value entry).</summary>
    public const string Key = "sources:runs";
    public const string DriverKey = "external-tool";
    public const int MaxRuns = 20;
    public const int KeptLogLines = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly object _gate = new();

    public IReadOnlyList<ExternalToolRunRecord> Load()
    {
        try
        {
            lock (_gate)
            {
                MoveLegacyRuns();

                return Run(() => jobs.ListAsync(TransferKind.ToolRun, MaxRuns))
                    .Select(FromJob)
                    .Where(r => r.HasValue)
                    .Select(r => r!.Value)
                    .OrderBy(r => r.Order)
                    .Select(r => r.Record)
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The run history couldn't be read; starting from none");
            return [];
        }
    }

    public void Save(IEnumerable<ExternalToolRun> runs)
        => Save(runs.Take(MaxRuns).Select(ExternalToolRunRecord.From).ToList());

    private void Save(IReadOnlyList<ExternalToolRunRecord> records)
    {
        var now = DateTime.UtcNow;
        var list = records.Take(MaxRuns).Select((r, i) => ToJob(r, i, now)).ToList();

        lock (_gate)
            Run(async () => { await jobs.ReplaceAsync(TransferKind.ToolRun, list); return 0; });
    }

    private void MoveLegacyRuns()
    {
        if (legacy?.Get(Key) is not { } json)
            return;

        try
        {
            var records = JsonSerializer.Deserialize<List<ExternalToolRunRecord>>(json, Json) ?? [];

            if (Run(() => jobs.ListAsync(TransferKind.ToolRun, 1)).Count == 0)
                Run(async () => { await jobs.ReplaceAsync(TransferKind.ToolRun, records.Take(MaxRuns).Select((r, i) => ToJob(r, i, DateTime.UtcNow)).ToList()); return 0; });

            legacy.Set(Key, null);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The older run history couldn't be moved over");
        }
    }

    private static T Run<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    /// <summary>What a job keeps of a run beyond the job's own fields.</summary>
    private sealed record RunState(ExternalTool Tool, int AppId, string InstallRoot, ExternalToolRunStatus Status, int? ExitCode, string? LastLine, bool AddedToLibrary, int Order);

    public static TransferJob ToJob(ExternalToolRunRecord run, int order, DateTime now) => new()
    {
        Id = run.Id,
        Kind = TransferKind.ToolRun,
        Status = run.Status switch
        {
            ExternalToolRunStatus.Running => TransferStatus.Running,
            ExternalToolRunStatus.Succeeded => TransferStatus.Completed,
            ExternalToolRunStatus.Failed => TransferStatus.Failed,
            ExternalToolRunStatus.Stopped => TransferStatus.Cancelled,
            _ => TransferStatus.Interrupted,
        },
        CatalogKey = run.AppId > 0 ? CatalogKey.ForSteam(run.AppId) : default,
        Title = run.Title,
        SourceKind = GameSourceKind.Depot,
        DriverKey = DriverKey,
        SourceLabel = run.Tool.Name,
        Destination = run.InstallRoot,
        Progress = run.Progress,
        LogTail = run.Log.TakeLast(KeptLogLines).ToList(),
        Error = run.Status == ExternalToolRunStatus.Failed ? new TransferError("tool-failed", run.LastLine ?? $"The tool exited with {run.ExitCode}") : null,
        DriverState = JsonSerializer.Serialize(new RunState(run.Tool, run.AppId, run.InstallRoot, run.Status, run.ExitCode, run.LastLine, run.AddedToLibrary, order), Json),
        CreatedOn = run.StartedAt == default ? now : run.StartedAt.ToUniversalTime(),
        StartedOn = run.StartedAt == default ? null : run.StartedAt.ToUniversalTime(),
        UpdatedOn = now,
    };

    private static (ExternalToolRunRecord Record, int Order)? FromJob(TransferJob job)
    {
        if (job.DriverKey != DriverKey || job.DriverState == null)
            return null;

        var state = JsonSerializer.Deserialize<RunState>(job.DriverState, Json);

        if (state == null)
            return null;

        return (new ExternalToolRunRecord
        {
            Id = job.Id,
            Tool = state.Tool,
            AppId = state.AppId,
            Title = job.Title,
            InstallRoot = state.InstallRoot,
            StartedAt = (job.StartedOn ?? job.CreatedOn).ToLocalTime(),
            Status = state.Status,
            ExitCode = state.ExitCode,
            Progress = job.Progress,
            LastLine = state.LastLine,
            AddedToLibrary = state.AddedToLibrary,
            Log = job.LogTail,
        }, state.Order);
    }
}
