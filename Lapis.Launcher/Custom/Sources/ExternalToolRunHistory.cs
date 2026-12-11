using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// The external tool runs Downloads shows, kept in <c>lapis.db</c> (<c>sources:runs</c>, newest first, at most
/// <see cref="MaxRuns"/>) so they outlive the launcher: a run still going when it closed comes back interrupted.
/// </summary>
public sealed class ExternalToolRunHistory(LapisStore store, ILogger<ExternalToolRunHistory>? logger = null)
{
    public const string Key = "sources:runs";
    public const int MaxRuns = 20;
    public const int KeptLogLines = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly object _gate = new();

    public IReadOnlyList<ExternalToolRunRecord> Load()
    {
        try
        {
            lock (_gate)
                return store.Get(Key) is { } json ? JsonSerializer.Deserialize<List<ExternalToolRunRecord>>(json, Json) ?? [] : [];
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The run history couldn't be read; starting from none");
            return [];
        }
    }

    public void Save(IEnumerable<ExternalToolRun> runs)
    {
        var records = runs.Take(MaxRuns).Select(ExternalToolRunRecord.From).ToList();

        lock (_gate)
            store.Set(Key, JsonSerializer.Serialize(records, Json));
    }
}
