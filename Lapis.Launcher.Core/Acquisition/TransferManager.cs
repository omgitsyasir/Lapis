using System.Collections.Concurrent;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Core.Acquisition;

/// <summary>What to transfer, and where from. Everything a transfer needs to create the game's record first.</summary>
/// <param name="DriverKey">The <see cref="IAcquisitionDriver.Key"/>, or a longer key that starts with it plus a dot (<c>depot.{toolId}</c>).</param>
/// <param name="Destination">The game's folder.</param>
/// <param name="Source">The record's source binding for this transfer; defaults from the driver.</param>
/// <param name="DriverState">Driver-specific detail (JSON), kept with the job so a resume can use it.</param>
/// <param name="JobId">An id for the job, for a caller that wants to follow it before it exists (default: made).</param>
public sealed record TransferRequest(
    CatalogKey Key,
    string Title,
    string DriverKey,
    string Destination,
    TransferKind Kind = TransferKind.ToolRun,
    string? SourceLabel = null,
    GameSource? Source = null,
    GameMetadata? Metadata = null,
    IReadOnlyList<ArtworkImage>? Artwork = null,
    string? DriverState = null,
    Guid? JobId = null);

public sealed class TransferChangedEventArgs(TransferJob job) : EventArgs
{
    public TransferJob Job { get; } = job;
}

public sealed record TransferManagerOptions
{
    /// <summary>Transfers running at once; the rest wait their turn as <see cref="TransferStatus.Queued"/>.</summary>
    public int MaxConcurrent { get; init; } = 2;

    /// <summary>How often a running job's progress is written to records.db (status changes are written at once).</summary>
    public TimeSpan ProgressSaveInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How many finished jobs are kept.</summary>
    public int KeepFinished { get; init; } = 50;

    public const string DownloadStep = "1/2 Downloading";
    public const string ConfigureStep = "2/2 Configuring";
}

/// <summary>
/// The one transfer queue: every game's files arrive through it, whatever the driver (a depot tool now, a Lapis
/// server and the P2P swarm later). <b>Record first</b>: <see cref="EnqueueAsync"/> makes or finds the game's
/// record (its canonical key and what the catalog says about it), moves it to <see cref="GameState.Queued"/> and
/// persists the <see cref="TransferJob"/> in records.db before any driver is asked for a byte. A driver
/// delivers files into the destination; the <see cref="PostAcquisitionPipeline"/> then makes them a game
/// (<c>Queued → Transferring → Staged → Installed</c>). Failures become <see cref="TransferJob.Error"/>s with a
/// retry; a job still running when the launcher stopped comes back <see cref="TransferStatus.Interrupted"/>
/// (<see cref="RecoverAsync"/>) with Resume and Discard. A driver never throws into a caller.
/// </summary>
public sealed class TransferManager : IDisposable
{
    private readonly ITransferJobStore _jobs;
    private readonly ICatalogService _catalog;
    private readonly IGameRecordRegistrar _registrar;
    private readonly IGameMetadataStore _metadata;
    private readonly IReadOnlyList<IAcquisitionDriver> _drivers;
    private readonly PostAcquisitionPipeline _pipeline;
    private readonly TransferManagerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentDictionary<Guid, Running> _running = new();
    private readonly object _gate = new();

    public TransferManager(
        ITransferJobStore jobs,
        ICatalogService catalog,
        IGameRecordRegistrar registrar,
        IGameMetadataStore metadata,
        IEnumerable<IAcquisitionDriver> drivers,
        PostAcquisitionPipeline pipeline,
        TransferManagerOptions? options = null,
        TimeProvider? time = null,
        ILogger<TransferManager>? logger = null)
    {
        _jobs = jobs;
        _catalog = catalog;
        _registrar = registrar;
        _metadata = metadata;
        _drivers = drivers.ToList();
        _pipeline = pipeline;
        _options = options ?? new TransferManagerOptions();
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _slots = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrent));
    }

    private sealed record Running(CancellationTokenSource Cancellation, Task Task);

    /// <summary>Raised whenever a job changes (progress included), on any thread.</summary>
    public event EventHandler<TransferChangedEventArgs>? JobChanged;

    /// <summary>The driver for <paramref name="key"/>: an exact key, else the one the key's prefix before a dot names.</summary>
    public IAcquisitionDriver? FindDriver(string key)
        => _drivers.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase))
           ?? (key.IndexOf('.') is > 0 and var dot ? _drivers.FirstOrDefault(d => string.Equals(d.Key, key[..dot], StringComparison.OrdinalIgnoreCase)) : null);

    /// <summary>
    /// Creates (or finds) the game's record, queues it and persists the job, then starts it in the background.
    /// A game that already has an active job returns that job (one transfer per game). Throws
    /// <see cref="InvalidOperationException"/> for an unknown driver or a game that can't be queued (it's running).
    /// </summary>
    public async Task<TransferJob> EnqueueAsync(TransferRequest request, CancellationToken cancellationToken = default)
    {
        var driver = FindDriver(request.DriverKey)
                     ?? throw new InvalidOperationException($"No acquisition driver is registered as '{request.DriverKey}'.");

        if (string.IsNullOrWhiteSpace(request.Destination))
            throw new ArgumentException("A transfer needs a destination folder.", nameof(request));

        foreach (var active in await _jobs.ListAsync(200, cancellationToken).ConfigureAwait(false))
        {
            if (active.IsActive && active.CatalogKey == request.Key && !request.Key.IsEmpty)
                return active;
        }

        var source = request.Source ?? new GameSource(driver.SourceKind, request.DriverKey, "", request.Key.ToString(), request.SourceLabel ?? driver.DisplayName);

        // Record first: the game exists, under its catalog key, with what's known about it, before a byte moves
        var ensured = await _registrar.EnsureRecordAsync(new RecordSeed(request.Key, request.Title, source, request.Metadata, request.Artwork), cancellationToken).ConfigureAwait(false);
        var game = ensured.Game;

        if (request.Metadata != null || request.Artwork is { Count: > 0 })
            await _metadata.SaveAsync(game.Id, request.Metadata ?? GameMetadata.Empty, request.Artwork ?? [], cancellationToken: cancellationToken).ConfigureAwait(false);

        var resting = game.State is GameState.Queued or GameState.Transferring or GameState.Running ? (GameState?)null : game.State;
        var change = await _registrar.SetStateAsync(game.Id, GameState.Queued, "Waiting to start", cancellationToken).ConfigureAwait(false);

        if (!change.Applied)
        {
            if (ensured.Created)
                await _registrar.RevertAsync(game.Id, deleteIfEmpty: true, cancellationToken: cancellationToken).ConfigureAwait(false);

            throw new InvalidOperationException(change.Reason ?? GameStateTransitions.Describe(change.From, change.To));
        }

        var now = _time.GetUtcNow().UtcDateTime;

        var job = new TransferJob
        {
            Id = request.JobId is { } wanted && wanted != Guid.Empty ? wanted : Guid.NewGuid(),
            Kind = request.Kind,
            Status = TransferStatus.Queued,
            CatalogKey = request.Key,
            RecordId = game.Id,
            Title = string.IsNullOrWhiteSpace(request.Title) ? game.Title : request.Title,
            SourceKind = source.Kind,
            DriverKey = request.DriverKey,
            SourceLabel = request.SourceLabel ?? source.Label ?? driver.DisplayName,
            Destination = request.Destination,
            Steps = [new TransferStep(TransferManagerOptions.DownloadStep, TransferStatus.Queued), new TransferStep(TransferManagerOptions.ConfigureStep, TransferStatus.Queued)],
            DriverState = request.DriverState,
            RecordCreated = ensured.Created,
            PreviousState = resting,
            Attempt = 1,
            CreatedOn = now,
            UpdatedOn = now,
        };

        // Persisted before the driver is asked for anything
        await _jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);
        Raise(job);

        Start(job.Id);
        return job;
    }

    /// <summary>The job, as stored.</summary>
    public Task<TransferJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) => _jobs.GetAsync(jobId, cancellationToken);

    public Task<IReadOnlyList<TransferJob>> ListAsync(int max = 50, CancellationToken cancellationToken = default) => _jobs.ListAsync(max, cancellationToken);

    /// <summary>
    /// Starts a job that stopped (interrupted by a restart, cancelled, or failed with a retryable error) again.
    /// When its files had already arrived, only the post-acquisition steps run. Null when there's no such job or
    /// it can't be resumed.
    /// </summary>
    public async Task<TransferJob?> ResumeAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await _jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false);

        if (job == null || !job.CanResume || _running.ContainsKey(jobId))
            return null;

        if (job.RecordId is { } recordId)
        {
            var change = await _registrar.SetStateAsync(recordId, GameState.Queued, "Waiting to start", cancellationToken).ConfigureAwait(false);

            if (!change.Applied)
                return null;
        }

        var now = _time.GetUtcNow().UtcDateTime;

        var resumed = job with
        {
            Status = TransferStatus.Queued,
            Error = null,
            EndedOn = null,
            Attempt = job.Attempt + 1,
            UpdatedOn = now,
            Steps = job.Steps.Select(s => s.Status == TransferStatus.Completed ? s : s with { Status = TransferStatus.Queued, Progress = null }).ToList(),
        };

        await _jobs.SaveAsync(resumed, cancellationToken).ConfigureAwait(false);
        Raise(resumed);

        Start(jobId);
        return resumed;
    }

    /// <summary>Stops a running or waiting job (it ends <see cref="TransferStatus.Cancelled"/>, resumable). False when it isn't active.</summary>
    public async Task<bool> CancelAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        if (_running.TryGetValue(jobId, out var running))
        {
            await running.Cancellation.CancelAsync().ConfigureAwait(false);
            return true;
        }

        // Not running here: an interrupted job is settled as cancelled
        var job = await _jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false);

        if (job is not { Status: TransferStatus.Interrupted or TransferStatus.Queued or TransferStatus.Paused })
            return false;

        await FinishAsync(job, TransferStatus.Cancelled, null, revert: true, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Forgets a job: stops it, removes it and, when the transfer made the game's record and nothing else holds
    /// it, the record too. The downloaded files stay unless <paramref name="deleteFiles"/>.
    /// </summary>
    public async Task<bool> DiscardAsync(Guid jobId, bool deleteFiles = false, CancellationToken cancellationToken = default)
    {
        if (_running.TryGetValue(jobId, out var running))
        {
            await running.Cancellation.CancelAsync().ConfigureAwait(false);

            try
            {
                await running.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        var job = await _jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false);

        if (job == null)
            return false;

        if (job.RecordId is { } recordId && job.Status != TransferStatus.Completed)
            await _registrar.RevertAsync(recordId, deleteIfEmpty: job.RecordCreated, job.PreviousState, "Transfer discarded", cancellationToken).ConfigureAwait(false);

        if (deleteFiles && job.Status != TransferStatus.Completed && !string.IsNullOrWhiteSpace(job.Destination) && Directory.Exists(job.Destination))
        {
            try
            {
                Directory.Delete(job.Destination, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "[Transfers] {Folder} couldn't be deleted", job.Destination);
            }
        }

        await _jobs.DeleteAsync(jobId, cancellationToken).ConfigureAwait(false);
        Raise(job with { Status = TransferStatus.Cancelled });
        return true;
    }

    /// <summary>
    /// For the launcher's start: jobs still marked active (nothing here is running them) become
    /// <see cref="TransferStatus.Interrupted"/>, and their records, still <see cref="GameState.Transferring"/>,
    /// go back to <see cref="GameState.Queued"/>. Returns the interrupted jobs; none is started again until the
    /// player resumes it.
    /// </summary>
    public async Task<IReadOnlyList<TransferJob>> RecoverAsync(CancellationToken cancellationToken = default)
    {
        var count = await _jobs.MarkInterruptedAsync(cancellationToken).ConfigureAwait(false);
        var interrupted = (await _jobs.ListAsync(200, cancellationToken).ConfigureAwait(false)).Where(j => j.Status == TransferStatus.Interrupted).ToList();

        var records = interrupted.Where(j => j.RecordId != null).Select(j => j.RecordId!.Value).Distinct().ToList();

        if (records.Count > 0)
            await _registrar.RecoverInterruptedAsync(records, cancellationToken).ConfigureAwait(false);

        if (count > 0)
            _logger.LogInformation("[Transfers] {Count} transfer(s) were interrupted by the last shutdown", count);

        foreach (var job in interrupted)
            Raise(job);

        return interrupted;
    }

    /// <summary>Completes when <paramref name="jobId"/>'s current run has ended (immediately when it isn't running).</summary>
    public Task WaitAsync(Guid jobId, CancellationToken cancellationToken = default)
        => _running.TryGetValue(jobId, out var running) ? running.Task.WaitAsync(cancellationToken) : Task.CompletedTask;

    /// <summary>Completes when no job is running or waiting for a slot.</summary>
    public async Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var tasks = _running.Values.Select(r => r.Task).ToArray();

            if (tasks.Length == 0)
                return;

            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void Start(Guid jobId)
    {
        lock (_gate)
        {
            var cancellation = new CancellationTokenSource();
            var task = Task.Run(() => RunAsync(jobId, cancellation.Token));

            _running[jobId] = new Running(cancellation, task);

            _ = task.ContinueWith(_ =>
            {
                if (_running.TryRemove(jobId, out var done))
                    done.Cancellation.Dispose();
            }, TaskScheduler.Default);
        }
    }

    private async Task RunAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var acquired = false;
        TransferJob? job = null;

        try
        {
            await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            job = await _jobs.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);

            if (job == null || job.Status != TransferStatus.Queued)
                return;

            await ExecuteAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped before or while it ran: settled as cancelled below
            job = await _jobs.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);

            if (job is { IsActive: true })
                await FinishAsync(job, TransferStatus.Cancelled, null, revert: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Transfers] {JobId} failed unexpectedly", jobId);
            job = await _jobs.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);

            if (job is { IsActive: true })
                await FinishAsync(job, TransferStatus.Failed, new TransferError("manager.exception", ex.Message), revert: true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (acquired)
                _slots.Release();
        }
    }

    private async Task ExecuteAsync(TransferJob job, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;

        job = job with { Status = TransferStatus.Running, StartedOn = job.StartedOn ?? now, UpdatedOn = now, Error = null };

        if (!job.DownloadCompleted)
            job = WithStep(job, 0, TransferStatus.Running);

        await SaveAsync(job).ConfigureAwait(false);

        if (job.RecordId is { } recordId)
            await _registrar.SetStateAsync(recordId, GameState.Transferring, "Transferring", CancellationToken.None).ConfigureAwait(false);

        // Download
        if (!job.DownloadCompleted)
        {
            var driver = FindDriver(job.DriverKey);

            if (driver == null)
            {
                await FinishAsync(job, TransferStatus.Failed, new TransferError("driver.missing", $"No acquisition driver '{job.DriverKey}' is installed.", Retryable: false, Action: "Install or enable the source, then retry."), revert: true, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            var progress = new JobProgress(this, job);
            TransferJob result;

            try
            {
                result = await driver.AcquireAsync(job, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A driver fails soft: its error is the job's, never an exception into a caller
                _logger.LogWarning(ex, "[Transfers] {Driver} threw for {Title}", driver.Key, job.Title);
                result = job with { Status = TransferStatus.Failed, Error = new TransferError("driver.exception", ex.Message) };
            }

            job = progress.Latest with { DriverState = result.DriverState ?? progress.Latest.DriverState };

            if (result.Status == TransferStatus.Cancelled || cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            if (result.Status != TransferStatus.Completed)
            {
                var error = result.Error ?? new TransferError("driver.failed", $"{driver.DisplayName} didn't finish {job.Title}.");

                await FinishAsync(job with { BytesDone = result.BytesDone, BytesTotal = result.BytesTotal, LogTail = result.LogTail.Count > 0 ? result.LogTail : job.LogTail },
                    TransferStatus.Failed, error, revert: true, CancellationToken.None).ConfigureAwait(false);

                return;
            }

            job = WithStep(job with { Progress = 1, LogTail = result.LogTail.Count > 0 ? result.LogTail : job.LogTail }, 0, TransferStatus.Completed, 1);
            job = WithStep(job, 1, TransferStatus.Running, 0);
            await SaveAsync(job).ConfigureAwait(false);
        }
        else
        {
            job = WithStep(job, 1, TransferStatus.Running, 0);
            await SaveAsync(job).ConfigureAwait(false);
        }

        // Make the files a game
        var game = job.RecordId is { } id ? await _catalog.GetAsync(id, cancellationToken).ConfigureAwait(false) : null;

        if (game == null)
        {
            await FinishAsync(job, TransferStatus.Failed, new TransferError("record.missing", "The game's record is gone.", Retryable: false), revert: false, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        var context = new PipelineContext(job, game, job.Destination ?? "");

        // The steps read the record fresh after they write to it
        context.Refresh = async token =>
        {
            if (await _catalog.GetAsync(game.Id, token).ConfigureAwait(false) is { } fresh)
                context.Game = fresh;
        };

        PipelineResult outcome;
        var configuring = new ConfigureProgress(this, job);

        try
        {
            outcome = await _pipeline.RunAsync(context, configuring, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            job = configuring.Latest;
        }

        if (!outcome.Succeeded)
        {
            // The files are here; the game stays staged with the step's error, and Retry runs the steps again
            if (job.RecordId is { } failedId && outcome.FailedStep != "register")
                await _registrar.SetStateAsync(failedId, GameState.Staged, outcome.Detail, CancellationToken.None).ConfigureAwait(false);

            await FinishAsync(job, TransferStatus.Failed, outcome.Error, revert: outcome.FailedStep == "register", CancellationToken.None).ConfigureAwait(false);
            return;
        }

        job = WithStep(job, 1, TransferStatus.Completed, 1) with { Progress = 1 };

        if (outcome.Warnings.Count > 0)
            job = job with { LogTail = Tail(job.LogTail.Concat(outcome.Warnings.Select(w => "! " + w))) };

        await FinishAsync(job, TransferStatus.Completed, null, revert: false, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task FinishAsync(TransferJob job, TransferStatus status, TransferError? error, bool revert, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;

        var steps = job.Steps.ToList();

        if (status == TransferStatus.Completed)
        {
            steps = steps.Select(s => s with { Status = TransferStatus.Completed }).ToList();
        }
        else
        {
            // Where it stopped: the first unfinished step carries the status, the ones after it wait
            var at = steps.FindIndex(s => s.Status != TransferStatus.Completed);

            for (var i = Math.Max(at, 0); i < steps.Count && at >= 0; i++)
                steps[i] = steps[i] with { Status = i == at ? status : TransferStatus.Queued, Progress = i == at ? steps[i].Progress : null };
        }

        var finished = job with
        {
            Status = status,
            Error = error,
            EndedOn = now,
            UpdatedOn = now,
            BytesPerSecond = null,
            Steps = steps,
        };

        if (job.RecordId is { } recordId && revert)
        {
            var back = await _registrar.RevertAsync(recordId, deleteIfEmpty: false, job.PreviousState, error?.Message, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("[Transfers] {Title} is {State} again ({Status})", job.Title, back, status);
        }

        await SaveAsync(finished).ConfigureAwait(false);

        try
        {
            await _jobs.PruneAsync(_options.KeepFinished, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Transfers] Finished jobs couldn't be pruned");
        }
    }

    private async Task SaveAsync(TransferJob job)
    {
        await _jobs.SaveAsync(job with { UpdatedOn = _time.GetUtcNow().UtcDateTime }, CancellationToken.None).ConfigureAwait(false);
        Raise(job);
    }

    private void Raise(TransferJob job)
    {
        try
        {
            JobChanged?.Invoke(this, new TransferChangedEventArgs(job));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Transfers] A JobChanged listener threw");
        }
    }

    private static TransferJob WithStep(TransferJob job, int index, TransferStatus status, double? progress = null)
    {
        var steps = job.Steps.ToList();

        if (index < steps.Count)
            steps[index] = steps[index] with { Status = status, Progress = progress ?? steps[index].Progress };

        return job with { Steps = steps };
    }

    private static IReadOnlyList<string> Tail(IEnumerable<string> lines, int max = 50)
    {
        var list = lines.ToList();
        return list.Count <= max ? list : list.GetRange(list.Count - max, max);
    }

    public void Dispose()
    {
        foreach (var running in _running.Values)
        {
            try
            {
                running.Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _slots.Dispose();
    }

    /// <summary>The download step's progress: persisted at most every <see cref="TransferManagerOptions.ProgressSaveInterval"/>, shown at once.</summary>
    private sealed class JobProgress(TransferManager owner, TransferJob job) : ITransferProgress
    {
        private readonly object _lock = new();
        private TransferJob _latest = job;
        private DateTime _savedAt = DateTime.MinValue;

        public TransferJob Latest
        {
            get
            {
                lock (_lock)
                    return _latest;
            }
        }

        public void Report(TransferJob reported)
        {
            TransferJob snapshot;
            var save = false;

            lock (_lock)
            {
                _latest = _latest with
                {
                    BytesDone = reported.BytesDone,
                    BytesTotal = reported.BytesTotal ?? _latest.BytesTotal,
                    Progress = reported.Progress,
                    BytesPerSecond = reported.BytesPerSecond,
                    DriverState = reported.DriverState ?? _latest.DriverState,
                    LogTail = reported.LogTail.Count > 0 ? reported.LogTail : _latest.LogTail,
                    Steps = _latest.Steps.Select((s, i) => i == 0 ? s with { Progress = reported.Progress ?? s.Progress } : s).ToList(),
                };

                snapshot = _latest;

                var now = owner._time.GetUtcNow().UtcDateTime;

                if (now - _savedAt >= owner._options.ProgressSaveInterval)
                {
                    _savedAt = now;
                    save = true;
                }
            }

            if (save)
                _ = owner._jobs.SaveAsync(snapshot with { UpdatedOn = owner._time.GetUtcNow().UtcDateTime }, CancellationToken.None);

            owner.Raise(snapshot);
        }

        public void Log(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;

            TransferJob snapshot;

            lock (_lock)
                _latest = snapshot = _latest with { LogTail = Tail(_latest.LogTail.Append(line)) };

            owner.Raise(snapshot);
        }
    }

    /// <summary>The configuring step's progress: which pipeline step is running.</summary>
    private sealed class ConfigureProgress(TransferManager owner, TransferJob job) : IProgress<PipelineProgress>
    {
        public TransferJob Latest { get; private set; } = job;

        public void Report(PipelineProgress value)
        {
            Latest = WithStep(Latest, 1, TransferStatus.Running, value.Fraction) with { Progress = value.Fraction };

            if (value.Step != "done")
                Latest = Latest with { LogTail = Tail(Latest.LogTail.Append(value.Label + "…")) };

            _ = owner._jobs.SaveAsync(Latest with { UpdatedOn = owner._time.GetUtcNow().UtcDateTime }, CancellationToken.None);
            owner.Raise(Latest);
        }
    }
}
