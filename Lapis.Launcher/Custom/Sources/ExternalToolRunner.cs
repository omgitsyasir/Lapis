using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Records;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Sources;

public enum ExternalToolRunStatus
{
    Running,
    Succeeded,
    Failed,
    Stopped,

    /// <summary>Still running when the launcher closed (restored from the run history): Resume starts it again.</summary>
    Interrupted,
}

/// <summary>
/// One run of an external tool, shown in Downloads and on the game's Discover page: the game (title and cached
/// poster), the tool as its source, its output, progress read from it, and how it ended.
/// </summary>
public sealed partial class ExternalToolRun : ObservableObject
{
    public const int MaxLogLines = 500;

    private readonly Action<ExternalToolRun> _stop;
    private readonly Action<ExternalToolRun>? _retry;

    internal ExternalToolRun(ExternalTool tool, ExternalToolContext context, Action<ExternalToolRun> stop, Action<ExternalToolRun>? retry = null, Guid? id = null, DateTime? startedAt = null)
    {
        Tool = tool;
        Context = context;
        _stop = stop;
        _retry = retry;
        Id = id ?? Guid.NewGuid();
        StartedAt = startedAt ?? DateTime.Now;
    }

    public Guid Id { get; }

    public ExternalTool Tool { get; }

    public ExternalToolContext Context { get; }

    /// <summary>The game's title, as the player knows it (the tool is <see cref="SourceLabel"/>, never part of it).</summary>
    public string Title => Context.Title;

    /// <summary>Where the game is coming from: the tool's name, shown as a badge.</summary>
    public string SourceLabel => Tool.Name;

    public string Heading => $"{Context.Title} · {Tool.Name}";

    public DateTime StartedAt { get; }

    public ObservableCollection<string> Log { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(StatusText), nameof(CanRetry), nameof(RetryLabel), nameof(HasError), nameof(ErrorText), nameof(IsDone))]
    private ExternalToolRunStatus _status = ExternalToolRunStatus.Running;

    /// <summary>0–100 when the output said how far along it is, else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgress), nameof(StatusText))]
    private double? _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorText))]
    private string _lastLine = "Starting…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ErrorText))]
    private int? _exitCode;

    /// <summary>Whether the run's install folder was added to My Library as this game (set when it succeeds).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasError), nameof(ErrorText))]
    private bool _addedToLibrary;

    /// <summary>The game's cached 2:3 cover (<see cref="RecordArtwork"/>), once there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPoster))]
    private string? _posterPath;

    public bool HasPoster => !string.IsNullOrEmpty(PosterPath);

    public bool IsRunning => Status == ExternalToolRunStatus.Running;

    public bool IsDone => Status == ExternalToolRunStatus.Succeeded && AddedToLibrary;

    public bool HasProgress => Progress != null;

    /// <summary>Whether it can be started again: it failed, was stopped, or the launcher closed under it.</summary>
    public bool CanRetry => _retry != null && Status is ExternalToolRunStatus.Failed or ExternalToolRunStatus.Stopped or ExternalToolRunStatus.Interrupted;

    public string RetryLabel => Status == ExternalToolRunStatus.Interrupted ? "Resume" : "Retry";

    /// <summary>Whether the run ended badly: failed, interrupted, or finished with nothing in the game's folder.</summary>
    public bool HasError => Status is ExternalToolRunStatus.Failed or ExternalToolRunStatus.Interrupted
                            || (Status == ExternalToolRunStatus.Succeeded && !AddedToLibrary);

    /// <summary>What went wrong, in a line: the tool's last words when it failed.</summary>
    public string? ErrorText => Status switch
    {
        ExternalToolRunStatus.Failed => string.IsNullOrWhiteSpace(LastLine) || LastLine == "Starting…"
            ? $"{Tool.Name} failed{(ExitCode is { } code ? $" (exit {code})" : "")}."
            : $"{Tool.Name} failed{(ExitCode is { } c ? $" (exit {c})" : "")}: {LastLine}",
        ExternalToolRunStatus.Interrupted => $"The launcher closed while {Tool.Name} was running. Resume starts it again.",
        ExternalToolRunStatus.Succeeded when !AddedToLibrary => $"{Tool.Name} finished, but nothing is in {Context.InstallDir}. Check where the tool writes the game.",
        _ => null,
    };

    public string StatusText => Status switch
    {
        ExternalToolRunStatus.Running when Progress is { } p => $"RUNNING · {p.ToString("0", CultureInfo.InvariantCulture)}%",
        ExternalToolRunStatus.Running => "RUNNING",
        ExternalToolRunStatus.Succeeded when AddedToLibrary => "DONE · IN MY LIBRARY",
        ExternalToolRunStatus.Succeeded => "DONE · NOTHING IN THE GAME'S FOLDER",
        ExternalToolRunStatus.Stopped => "STOPPED",
        ExternalToolRunStatus.Interrupted => "INTERRUPTED",
        _ => ExitCode is { } code ? $"FAILED · EXIT {code}" : "FAILED",
    };

    [RelayCommand]
    private void Stop() => _stop(this);

    /// <summary>Starts the tool again for the same game (Retry, or Resume after the launcher closed).</summary>
    [RelayCommand]
    private void Retry() => _retry?.Invoke(this);

    internal void Append(string line)
    {
        Log.Add(line);

        while (Log.Count > MaxLogLines)
            Log.RemoveAt(0);

        if (!string.IsNullOrWhiteSpace(line))
            LastLine = line.Trim();

        if (ExternalToolRunner.ReadProgress(line) is { } progress)
            Progress = progress;
    }
}

/// <summary>
/// Runs external tools (Settings → Sources) for Discover games: placeholders filled per argument, output
/// streamed into the run (progress read from percentages in it), and on exit the install folder's root is made
/// a library folder if it isn't one and the library is synced, so the game the tool put there shows in My
/// Library. Runs (newest first) are shown in Downloads and kept in <see cref="ExternalToolRunHistory"/>, so a
/// run the launcher closed under comes back as <see cref="ExternalToolRunStatus.Interrupted"/>.
/// </summary>
public sealed partial class ExternalToolRunner
{
    private readonly Dictionary<ExternalToolRun, Process> _processes = new();
    private readonly LocalLibrarySettings librarySettings;
    private readonly LocalFolderProvider? folders;
    private readonly LibrarySyncCoordinator? library;
    private readonly ILogger<ExternalToolRunner>? logger;
    private readonly ExternalToolRunHistory? _history;
    private readonly ExternalToolStore? _tools;
    private readonly RecordArtwork? _artwork;
    private readonly Lapis.Launcher.Core.Acquisition.TransferManager? _manager;
    private readonly Transfers.DepotAcquisitionDriver? _depot;
    private DateTime _savedAt;
    private bool _restoring;

    public ExternalToolRunner(
        LocalLibrarySettings librarySettings,
        LocalFolderProvider? folders = null,
        LibrarySyncCoordinator? library = null,
        ILogger<ExternalToolRunner>? logger = null,
        ExternalToolRunHistory? history = null,
        ExternalToolStore? tools = null,
        RecordArtwork? artwork = null,
        Lapis.Launcher.Core.Acquisition.TransferManager? manager = null,
        Transfers.DepotAcquisitionDriver? depot = null)
    {
        this.librarySettings = librarySettings;
        this.folders = folders;
        this.library = library;
        this.logger = logger;
        _history = history;
        _tools = tools;
        _artwork = artwork;
        _manager = manager;
        _depot = depot;

        Restore();

        Runs.CollectionChanged += (_, e) =>
        {
            Persist(force: true);
            OnManagedRunsChanged(e);
        };

        AttachManager();

        if (_artwork != null)
            _artwork.Changed += () => Dispatch(RefreshPosters);
    }

    /// <summary>How changes reach the UI thread; replaced in tests.</summary>
    internal Action<Action> Dispatch { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    public ObservableCollection<ExternalToolRun> Runs { get; } = new();

    public event Action<ExternalToolRun>? Finished;

    /// <summary>The newest run for a Steam game, if any (its Discover page shows it).</summary>
    public ExternalToolRun? LatestFor(int appId) => Runs.FirstOrDefault(r => r.Context.AppId == appId);

    /// <summary>The context for a Discover game: its install folder under the default install folder.</summary>
    public ExternalToolContext ContextFor(int appId, string title, IReadOnlyList<string>? installDirectories)
        => new(appId, title, librarySettings.InstallDirectory(installDirectories));

    /// <summary>
    /// Starts the tool again for <paramref name="run"/>'s game, with the tool as it's set up now (the run's own copy
    /// if it was removed), in place of the old run. Null when it can't start.
    /// </summary>
    public ExternalToolRun? Retry(ExternalToolRun run)
    {
        if (run.IsRunning)
            return null;

        if (Managed && RetryManaged(run) is { } resumed)
            return resumed;

        var tool = _tools?.List().FirstOrDefault(t => t.Id == run.Tool.Id) ?? run.Tool;

        Dispatch(() => Runs.Remove(run));

        try
        {
            return Start(tool, run.Context);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Tool} couldn't be started again", tool.Name);
            return null;
        }
    }

    private ExternalToolRun NewRun(ExternalTool tool, ExternalToolContext context, Guid? id = null, DateTime? startedAt = null)
    {
        var run = new ExternalToolRun(tool, context, StopRun, r => Retry(r), id, startedAt) { PosterPath = PosterFor(context) };

        run.PropertyChanged += (_, e) => Persist(force: e.PropertyName is nameof(ExternalToolRun.Status) or nameof(ExternalToolRun.AddedToLibrary));
        return run;
    }

    private string? PosterFor(ExternalToolContext context)
        => _artwork?.FindFor(Discover.DiscoverLibrary.CanonicalId(context.AppId), Lapis.SDK.Enums.MediaType.Cover);

    private void RefreshPosters()
    {
        foreach (var run in Runs.Where(r => !r.HasPoster))
            run.PosterPath = PosterFor(run.Context);
    }

    /// <summary>The runs from the history: one still running when the launcher closed is interrupted now.</summary>
    private void Restore()
    {
        if (_history == null && !Managed)
            return;

        _restoring = true;

        try
        {
            if (_history != null)
                RestoreCore(_history);

            RestoreManaged();
        }
        finally
        {
            _restoring = false;
        }
    }

    private void RestoreCore(ExternalToolRunHistory history)
    {
        foreach (var saved in history.Load())
        {
            if (Managed && Runs.Any(r => r.Id == saved.Id))
                continue;

            var run = NewRun(saved.Tool, new ExternalToolContext(saved.AppId, saved.Title, saved.InstallRoot), saved.Id, saved.StartedAt);

            foreach (var line in saved.Log)
                run.Log.Add(line);

            run.LastLine = saved.LastLine ?? run.LastLine;
            run.Progress = saved.Progress;
            run.ExitCode = saved.ExitCode;
            run.AddedToLibrary = saved.AddedToLibrary;
            run.Status = saved.Status == ExternalToolRunStatus.Running ? ExternalToolRunStatus.Interrupted : saved.Status;

            Runs.Add(run);
        }
    }

    /// <summary>Writes the runs to the history: at once for a status change, else at most every 2 s.</summary>
    private void Persist(bool force)
    {
        // With a transfer manager its jobs are the record: rewriting the history would drop the legacy runs' file
        if (Managed || _history == null || _restoring || (!force && DateTime.UtcNow - _savedAt < TimeSpan.FromSeconds(2)))
            return;

        _savedAt = DateTime.UtcNow;

        try
        {
            _history.Save(Runs.ToList());
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The run history couldn't be saved");
        }
    }

    /// <summary>The process a run would start, without starting it.</summary>
    public static ProcessStartInfo StartInfo(ExternalTool tool, ExternalToolContext context)
    {
        var command = ExternalToolArguments.Fill(tool.Command.Trim(), context);
        var arguments = ExternalToolArguments.Expand(tool.Arguments, context);
        var extension = Path.GetExtension(command).ToLowerInvariant();

        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(tool.WorkingDirectory) ? context.InstallDir : ExternalToolArguments.Fill(tool.WorkingDirectory, context),
        };

        // Scripts go through their interpreter; everything else runs as is
        if (extension == ".ps1")
        {
            info.FileName = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(command);
        }
        else if (extension == ".sh" && !OperatingSystem.IsWindows())
        {
            info.FileName = "/bin/sh";
            info.ArgumentList.Add(command);
        }
        else
        {
            info.FileName = command;
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        info.Environment["LAPIS_APP_ID"] = context.AppId.ToString(CultureInfo.InvariantCulture);
        info.Environment["LAPIS_TITLE"] = context.Title;
        info.Environment["LAPIS_INSTALL_DIR"] = context.InstallDir;
        info.Environment["LAPIS_INSTALL_ROOT"] = context.InstallRoot;

        return info;
    }

    public ExternalToolRun Start(ExternalTool tool, ExternalToolContext context)
    {
        if (tool.Problem() is { } problem)
            throw new InvalidOperationException(problem);

        if (Managed)
            return StartManaged(tool, context);

        var run = NewRun(tool, context);
        Dispatch(() => Runs.Insert(0, run));

        try
        {
            Directory.CreateDirectory(context.InstallRoot);

            if (string.IsNullOrWhiteSpace(tool.WorkingDirectory))
                Directory.CreateDirectory(context.InstallDir);

            var process = new Process { StartInfo = StartInfo(tool, context), EnableRaisingEvents = true };

            process.OutputDataReceived += (_, e) => { if (e.Data != null) Dispatch(() => run.Append(e.Data)); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) Dispatch(() => run.Append(e.Data)); };

            lock (_processes)
                _processes[run] = process;

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            logger?.LogInformation("[Sources] Started {Tool} for {Title} ({AppId})", tool.Name, context.Title, context.AppId);

            _ = WatchAsync(run, process);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Tool} couldn't start", tool.Name);

            lock (_processes)
                _processes.Remove(run);

            Dispatch(() =>
            {
                run.Append(ex.Message);
                run.Status = ExternalToolRunStatus.Failed;
            });

            Finished?.Invoke(run);
        }

        return run;
    }

    private async Task WatchAsync(ExternalToolRun run, Process process)
    {
        try
        {
            await process.WaitForExitAsync();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] Lost track of {Tool}", run.Tool.Name);
        }

        bool stopped;

        lock (_processes)
            stopped = !_processes.Remove(run);

        int? code = null;

        try
        {
            code = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
        }

        process.Dispose();

        var status = stopped ? ExternalToolRunStatus.Stopped
            : code == 0 ? ExternalToolRunStatus.Succeeded
            : ExternalToolRunStatus.Failed;

        logger?.LogInformation("[Sources] {Tool} for {Title} ended: {Status} ({Code})", run.Tool.Name, run.Context.Title, status, code);

        // A finished run's folder is this game from now on (its Steam id and title, even with no manifest in it);
        // a failed run's is only scanned, so a half-written folder never shows as a game of its own
        var added = status == ExternalToolRunStatus.Succeeded && RegisterAcquisition(run.Context);
        var poster = PosterFor(run.Context);

        Dispatch(() =>
        {
            run.ExitCode = code;
            run.AddedToLibrary = added;
            run.PosterPath ??= poster;
            run.Status = status;

            if (status == ExternalToolRunStatus.Succeeded)
                run.Progress = 100;

        });

        // Whatever the tool left, the library looks at it: a failed run may still have installed something
        EnsureLibraryFolder(run.Context.InstallRoot);
        library?.Request(LibrarySyncReason.Install);

        Finished?.Invoke(run);
    }

    /// <summary>
    /// Adds the run's install folder to the library as its game (<see cref="LocalLibrarySettings.Acquired"/>) when the
    /// tool left something there. False when the folder is missing or empty, or couldn't be recorded.
    /// </summary>
    internal bool RegisterAcquisition(ExternalToolContext context)
    {
        try
        {
            if (!Directory.Exists(context.InstallDir) || !Directory.EnumerateFileSystemEntries(context.InstallDir).Any())
                return false;

            librarySettings.Acquired(context.InstallDir, Discover.DiscoverLibrary.CanonicalId(context.AppId), context.Title);
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Folder} couldn't be added to the library", context.InstallDir);
            return false;
        }
    }

    /// <summary>Makes <paramref name="root"/> a folder the library scans, unless it already is.</summary>
    internal void EnsureLibraryFolder(string root)
    {
        try
        {
            var roots = folders?.Roots() ?? [];

            if (!roots.Any(r => LocalFolderScanner.SameFolder(r, root)))
                librarySettings.AddRoot(root);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Root} couldn't be added to the library folders", root);
        }
    }

    private void StopRun(ExternalToolRun run)
    {
        if (Managed && StopManaged(run))
            return;

        Process? process;

        lock (_processes)
        {
            if (!_processes.Remove(run, out process))
                return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Tool} couldn't be stopped", run.Tool.Name);
        }
    }

    /// <summary>The last percentage in a line of output (0–100), if any.</summary>
    public static double? ReadProgress(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return null;

        double? found = null;

        foreach (Match match in Percent().Matches(line))
            if (double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 100)
                found = value;

        return found;
    }

    [GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%")]
    private static partial Regex Percent();
}
