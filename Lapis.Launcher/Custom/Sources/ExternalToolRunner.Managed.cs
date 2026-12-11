using System;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Transfers;
using Lapis.Launcher.Records;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Sources;

/// <summary>
/// With a <see cref="TransferManager"/> and the depot driver, a run is a manager job: the record exists before the tool
/// starts, the manager persists the job (so a closed launcher shows it Interrupted, with Resume) and the
/// post-acquisition pipeline binds the folder, caches artwork and settles the game's state. The run here is the card's
/// view of that job; runs saved by the older runner stay readable.
/// </summary>
public sealed partial class ExternalToolRunner
{
    private bool Managed => _manager != null && _depot != null;

    private void AttachManager()
    {
        if (!Managed)
            return;

        _depot!.Output += (id, line) => Dispatch(() =>
        {
            if (Runs.FirstOrDefault(r => r.Id == id) is { } run)
                run.Append(line);
        });

        _manager!.JobChanged += (_, e) =>
        {
            if (e.Job.Kind == TransferKind.Depot)
                Dispatch(() => Mirror(e.Job));
        };
    }

    /// <summary>The runs of the manager's depot jobs, newest first; one that was active when the launcher closed is interrupted.</summary>
    private void RestoreManaged()
    {
        if (!Managed)
            return;

        try
        {
            var jobs = Task.Run(() => _manager!.ListAsync(100)).GetAwaiter().GetResult();

            foreach (var job in jobs.Where(j => j.Kind == TransferKind.Depot).OrderBy(j => j.CreatedOn))
            {
                if (DepotAcquisitionDriver.StateOf(job) is not { } state || Runs.Any(r => r.Id == job.Id))
                    continue;

                var run = NewRun(state.Tool, new ExternalToolContext(state.AppId, job.Title, state.InstallRoot), job.Id, job.CreatedOn.ToLocalTime());

                foreach (var line in job.LogTail)
                    run.Log.Add(line);

                if (job.LogTail.Count > 0)
                    run.LastLine = job.LogTail[^1].Trim();

                if (job.Error != null)
                    run.LastLine = job.Error.Message;

                run.ExitCode = state.ExitCode;
                run.Progress = job.Progress is { } p ? p * 100 : null;
                run.AddedToLibrary = job.Status == TransferStatus.Completed;
                run.Status = StatusOf(job.Status, restored: true);

                Runs.Insert(0, run);
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The transfer jobs couldn't be read");
        }
    }

    private static ExternalToolRunStatus StatusOf(TransferStatus status, bool restored = false) => status switch
    {
        TransferStatus.Completed => ExternalToolRunStatus.Succeeded,
        TransferStatus.Failed => ExternalToolRunStatus.Failed,
        TransferStatus.Cancelled => ExternalToolRunStatus.Stopped,
        TransferStatus.Interrupted => ExternalToolRunStatus.Interrupted,
        _ => restored ? ExternalToolRunStatus.Interrupted : ExternalToolRunStatus.Running,
    };

    private ExternalToolRun StartManaged(ExternalTool tool, ExternalToolContext context)
    {
        var run = NewRun(tool, context);
        Dispatch(() => Runs.Insert(0, run));

        _ = EnqueueAsync(run, tool, context);
        return run;
    }

    private async Task EnqueueAsync(ExternalToolRun run, ExternalTool tool, ExternalToolContext context)
    {
        try
        {
            await _manager!.EnqueueAsync(DepotAcquisitionDriver.RequestFor(tool, context, run.Id));
            logger?.LogInformation("[Sources] Queued {Tool} for {Title} ({AppId})", tool.Name, context.Title, context.AppId);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Tool} couldn't be queued", tool.Name);

            Dispatch(() =>
            {
                run.Append(ex.Message);
                run.Status = ExternalToolRunStatus.Failed;
            });

            Finished?.Invoke(run);
        }
    }

    /// <summary>Starts the run's job again (its record and any finished download are kept); null when it has none to resume.</summary>
    private ExternalToolRun? RetryManaged(ExternalToolRun run)
    {
        try
        {
            var job = Task.Run(() => _manager!.GetAsync(run.Id)).GetAwaiter().GetResult();

            if (job == null || !job.CanResume)
                return null;

            Dispatch(() =>
            {
                // Only the resumed attempt's events count from here
                if (!_seen.TryGetValue(run.Id, out var seen))
                    _seen[run.Id] = seen = new Seen { Attempt = job.Attempt };

                seen.MinAttempt = job.Attempt + 1;
                seen.Finished = false;
                run.Status = ExternalToolRunStatus.Running;
                run.LastLine = "Starting…";
            });

            _ = Task.Run(() => _manager!.ResumeAsync(run.Id));
            return run;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] {Tool} couldn't be resumed", run.Tool.Name);
            return null;
        }
    }

    private bool StopManaged(ExternalToolRun run)
    {
        if (Task.Run(() => _manager!.GetAsync(run.Id)).GetAwaiter().GetResult() == null)
            return false;

        _ = Task.Run(() => _manager!.CancelAsync(run.Id));
        return true;
    }

    /// <summary>Takes a removed (cleared) run's job out of the manager; a finished game's record and files stay.</summary>
    private void OnManagedRunsChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!Managed || e.Action != NotifyCollectionChangedAction.Remove || e.OldItems == null)
            return;

        foreach (ExternalToolRun run in e.OldItems)
        {
            var id = run.Id;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _manager!.DiscardAsync(id);
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "[Sources] A cleared run's job couldn't be removed");
                }
            });
        }
    }

    /// <summary>What a run has been told by its job: events reach the UI thread out of order, so a finished attempt stays finished.</summary>
    private sealed class Seen
    {
        public int Attempt;
        public int MinAttempt;
        public bool Finished;
    }

    private readonly System.Collections.Generic.Dictionary<Guid, Seen> _seen = new();

    /// <summary>Brings a run (UI thread) in line with its job.</summary>
    private void Mirror(TransferJob job)
    {
        if (Runs.FirstOrDefault(r => r.Id == job.Id) is not { } run)
            return;

        var status = StatusOf(job.Status);
        var finished = status != ExternalToolRunStatus.Running;

        if (!_seen.TryGetValue(job.Id, out var seen))
            _seen[job.Id] = seen = new Seen { Attempt = job.Attempt };

        // An event of an attempt the player has since resumed
        if (job.Attempt < seen.MinAttempt || job.Attempt < seen.Attempt)
            return;

        if (job.Attempt > seen.Attempt)
        {
            seen.Attempt = job.Attempt;
            seen.Finished = false;
        }

        // A late progress event never takes a finished attempt back to running
        if (seen.Finished && !finished)
            return;

        var first = finished && !seen.Finished;
        seen.Finished |= finished;

        if (job.Error != null && finished)
            run.LastLine = job.Error.Message;

        if (DepotAcquisitionDriver.StateOf(job)?.ExitCode is { } code)
            run.ExitCode = code;

        if (job.Progress is { } progress && !finished)
            run.Progress = Math.Max(run.Progress ?? 0, progress * 100);

        run.AddedToLibrary = job.Status == TransferStatus.Completed;
        run.PosterPath ??= PosterFor(run.Context);

        if (status == ExternalToolRunStatus.Succeeded)
            run.Progress = 100;

        run.Status = status;

        if (first)
        {
            // Whatever the tool left, the library looks at it: a failed run may still have installed something
            EnsureLibraryFolder(run.Context.InstallRoot);
            library?.Request(LibrarySyncReason.Install);
            Finished?.Invoke(run);
        }
    }
}
