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
}

/// <summary>One run of an external tool, shown in Downloads: its output, progress read from it, and how it ended.</summary>
public sealed partial class ExternalToolRun : ObservableObject
{
    public const int MaxLogLines = 500;

    private readonly Action<ExternalToolRun> _stop;

    internal ExternalToolRun(ExternalTool tool, ExternalToolContext context, Action<ExternalToolRun> stop)
    {
        Tool = tool;
        Context = context;
        _stop = stop;
    }

    public ExternalTool Tool { get; }

    public ExternalToolContext Context { get; }

    public string Heading => $"{Context.Title} · {Tool.Name}";

    public DateTime StartedAt { get; } = DateTime.Now;

    public ObservableCollection<string> Log { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(StatusText))]
    private ExternalToolRunStatus _status = ExternalToolRunStatus.Running;

    /// <summary>0–100 when the output said how far along it is, else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgress), nameof(StatusText))]
    private double? _progress;

    [ObservableProperty]
    private string _lastLine = "Starting…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int? _exitCode;

    /// <summary>Whether the run's install folder was added to My Library as this game (set when it succeeds).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _addedToLibrary;

    public bool IsRunning => Status == ExternalToolRunStatus.Running;

    public bool HasProgress => Progress != null;

    public string StatusText => Status switch
    {
        ExternalToolRunStatus.Running when Progress is { } p => $"RUNNING · {p.ToString("0", CultureInfo.InvariantCulture)}%",
        ExternalToolRunStatus.Running => "RUNNING",
        ExternalToolRunStatus.Succeeded when AddedToLibrary => "DONE · IN MY LIBRARY",
        ExternalToolRunStatus.Succeeded => "DONE · NOTHING IN THE GAME'S FOLDER",
        ExternalToolRunStatus.Stopped => "STOPPED",
        _ => ExitCode is { } code ? $"FAILED · EXIT {code}" : "FAILED",
    };

    [RelayCommand]
    private void Stop() => _stop(this);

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
/// Library. Runs are kept for the session (newest first), shown in Downloads.
/// </summary>
public sealed partial class ExternalToolRunner(
    LocalLibrarySettings librarySettings,
    LocalFolderProvider? folders = null,
    LibrarySyncCoordinator? library = null,
    ILogger<ExternalToolRunner>? logger = null)
{
    private readonly Dictionary<ExternalToolRun, Process> _processes = new();

    /// <summary>How changes reach the UI thread; replaced in tests.</summary>
    internal Action<Action> Dispatch { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    public ObservableCollection<ExternalToolRun> Runs { get; } = new();

    public event Action<ExternalToolRun>? Finished;

    /// <summary>The context for a Discover game: its install folder under the default install folder.</summary>
    public ExternalToolContext ContextFor(int appId, string title, IReadOnlyList<string>? installDirectories)
        => new(appId, title, librarySettings.InstallDirectory(installDirectories));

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

        var run = new ExternalToolRun(tool, context, StopRun);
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

        Dispatch(() =>
        {
            run.ExitCode = code;
            run.AddedToLibrary = added;
            run.Status = status;

            if (status == ExternalToolRunStatus.Succeeded)
                run.Progress = 100;

            if (status == ExternalToolRunStatus.Succeeded && !added)
                run.Append($"The tool finished, but {run.Context.InstallDir} is empty. Check where the tool writes the game (its arguments or working folder).");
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
