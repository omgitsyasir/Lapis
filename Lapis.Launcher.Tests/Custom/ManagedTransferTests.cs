using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Custom.Transfers;
using Lapis.Launcher.Records;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// Discover's depot runs as <see cref="TransferManager"/> jobs: the record exists before the tool starts, the manager
/// persists the job (restart → Interrupted → Resume) and the pipeline binds the folder to the record.
/// </summary>
public sealed class ManagedTransferTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-managed-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _records;
    private readonly LapisStore _store;
    private readonly ExternalToolStore _tools;
    private readonly DepotAcquisitionDriver _driver;
    private readonly TransferManager _manager;

    public ManagedTransferTests()
    {
        Directory.CreateDirectory(_folder);

        _records = new ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")).BuildServiceProvider();
        var records = _records.GetRequiredService<GameRecordStore>();
        _store = new LapisStore(records.DatabasePath, records.EnsureMigrated);
        _tools = new ExternalToolStore(_store);
        _driver = new DepotAcquisitionDriver(_tools);

        var registrar = _records.GetRequiredService<IGameRecordRegistrar>();
        var catalog = _records.GetRequiredService<ICatalogService>();
        var metadata = _records.GetRequiredService<IGameMetadataStore>();

        var pipeline = PipelineSteps.Default(registrar, catalog, metadata, null, null, [], null);
        _manager = new TransferManager(_records.GetRequiredService<ITransferJobStore>(), catalog, registrar, metadata, [_driver], pipeline);
    }

    public void Dispose()
    {
        _manager.Dispose();
        _records.Dispose();
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ExternalToolRunner Runner() => new(new LocalLibrarySettings(_store), tools: _tools, manager: _manager, depot: _driver)
    {
        Dispatch = action => { lock (this) action(); },
    };

    // Writes a program into the game's folder, prints a percentage, exits with the code
    private static ExternalTool Tool(int exitCode = 0, bool writeFiles = true) => OperatingSystem.IsWindows()
        ? new ExternalTool
        {
            Name = "Lapis Depot",
            Command = "cmd.exe",
            Arguments = writeFiles
                ? $"/c echo hello> \"{{installDir}}\\game.exe\" & echo fetching 40% & exit {exitCode}"
                : $"/c echo fetching 40% & exit {exitCode}",
        }
        : new ExternalTool
        {
            Name = "Lapis Depot",
            Command = "/bin/sh",
            Arguments = writeFiles
                ? $"-c \"echo hello > '{{installDir}}/game.exe'; echo fetching 40%; exit {exitCode}\""
                : $"-c \"echo fetching 40%; exit {exitCode}\"",
        };

    private async Task<ExternalToolRun> RunToEndAsync(ExternalToolRunner runner, ExternalTool tool, string title = "Portal")
    {
        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += run => finished.TrySetResult(run);

        runner.Start(tool, new ExternalToolContext(620, title, Path.Combine(_folder, "Installs")));
        return await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_run_is_a_manager_job_and_the_finished_folder_is_the_games_record()
    {
        var runner = Runner();
        var run = await RunToEndAsync(runner, Tool());

        Assert.Equal(ExternalToolRunStatus.Succeeded, run.Status);
        Assert.True(run.AddedToLibrary);
        Assert.Equal(100, run.Progress);
        Assert.Contains(run.Log, l => l.Contains("fetching 40%"));

        var game = await _records.GetRequiredService<ICatalogService>().ResolveAsync(CatalogKey.ForSteam(620));
        Assert.NotNull(game);
        Assert.True(game!.HasRecord);
        Assert.Equal(run.Context.InstallDir, game.Install!.Directory);
        Assert.True(game.State is GameState.Installed or GameState.Staged);
        Assert.Equal("Portal", game.Title);

        // The job is the manager's, kept as its own kind: the older runner's history is never written
        var jobs = _records.GetRequiredService<ITransferJobStore>();
        var job = Assert.Single(await jobs.ListAsync(TransferKind.Depot));
        Assert.Equal(run.Id, job.Id);
        Assert.Equal(game.Id, job.RecordId);
        Assert.Equal(TransferStatus.Completed, job.Status);
        Assert.Empty(await jobs.ListAsync(TransferKind.ToolRun));
    }

    [Fact]
    public async Task The_record_exists_before_the_tool_has_written_anything()
    {
        var runner = Runner();
        var catalog = _records.GetRequiredService<ICatalogService>();
        GameEntity? during = null;

        _manager.JobChanged += (_, e) =>
        {
            if (e.Job.Status == TransferStatus.Running && during == null && e.Job.RecordId is { } id)
                during = catalog.GetAsync(id).GetAwaiter().GetResult();
        };

        await RunToEndAsync(runner, Tool());

        Assert.NotNull(during);
        Assert.Equal(CatalogKey.ForSteam(620), during!.CatalogKey);
        Assert.True(during.State is GameState.Queued or GameState.Transferring, $"was {during.State}");
    }

    [Fact]
    public async Task A_failing_tool_fails_the_job_with_its_words_and_retry_resumes_the_same_job()
    {
        var runner = Runner();
        var run = await RunToEndAsync(runner, Tool(exitCode: 2, writeFiles: false));

        Assert.Equal(ExternalToolRunStatus.Failed, run.Status);
        Assert.True(run.CanRetry);
        Assert.Contains("fetching 40%", run.ErrorText);

        var jobs = _records.GetRequiredService<ITransferJobStore>();
        var failed = (await jobs.GetAsync(run.Id))!;
        Assert.Equal("tool.exit", failed.Error!.Code);

        // The player fixed the tool: resume starts the same job again
        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += r => finished.TrySetResult(r);

        _tools.Save(Tool(exitCode: 0) with { Id = run.Tool.Id });
        Assert.Same(run, runner.Retry(run));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var again = (await jobs.GetAsync(run.Id))!;
        Assert.Equal(2, again.Attempt);
        Assert.Equal(TransferStatus.Completed, again.Status);
        Assert.Equal(ExternalToolRunStatus.Succeeded, run.Status);
        Assert.Single(runner.Runs);
    }

    [Fact]
    public async Task A_job_the_launcher_closed_under_comes_back_interrupted_with_its_tool_and_resumes()
    {
        var jobs = _records.GetRequiredService<ITransferJobStore>();
        var context = new ExternalToolContext(620, "Portal", Path.Combine(_folder, "Installs"));
        var request = DepotAcquisitionDriver.RequestFor(Tool(), context);
        var queued = await _manager.EnqueueAsync(request);
        await _manager.WaitAsync(queued.Id);

        // Make it look like the process died mid-run
        var running = (await jobs.GetAsync(queued.Id))! with { Status = TransferStatus.Running, Error = null, Steps = [] };
        await jobs.SaveAsync(running);
        await _manager.RecoverAsync();

        var runner = Runner();
        var restored = Assert.Single(runner.Runs);

        Assert.Equal(ExternalToolRunStatus.Interrupted, restored.Status);
        Assert.Equal("Portal", restored.Title);
        Assert.Equal("Lapis Depot", restored.SourceLabel);
        Assert.True(restored.CanRetry);
        Assert.Equal("Resume", restored.RetryLabel);

        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += r => finished.TrySetResult(r);

        Assert.Same(restored, runner.Retry(restored));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ExternalToolRunStatus.Succeeded, restored.Status);
    }

    [Fact]
    public async Task Clearing_a_finished_run_takes_its_job_away_but_keeps_the_game()
    {
        var runner = Runner();
        var run = await RunToEndAsync(runner, Tool());
        var jobs = _records.GetRequiredService<ITransferJobStore>();

        runner.Runs.Remove(run);

        // The discard runs in the background
        for (var i = 0; i < 100 && await jobs.GetAsync(run.Id) != null; i++)
            await Task.Delay(50);

        Assert.Null(await jobs.GetAsync(run.Id));
        Assert.NotNull(await _records.GetRequiredService<ICatalogService>().ResolveAsync(CatalogKey.ForSteam(620)));
    }

    [Fact]
    public async Task Stopping_a_running_tool_cancels_the_job()
    {
        var slow = OperatingSystem.IsWindows()
            ? new ExternalTool { Name = "Slow", Command = "cmd.exe", Arguments = "/c ping -n 30 127.0.0.1 > nul" }
            : new ExternalTool { Name = "Slow", Command = "/bin/sh", Arguments = "-c \"sleep 30\"" };

        var runner = Runner();
        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += r => finished.TrySetResult(r);

        var run = runner.Start(slow, new ExternalToolContext(620, "Portal", Path.Combine(_folder, "Installs")));

        // Wait until the manager has it running
        var jobs = _records.GetRequiredService<ITransferJobStore>();
        for (var i = 0; i < 100 && (await jobs.GetAsync(run.Id))?.Status != TransferStatus.Running; i++)
            await Task.Delay(50);

        run.StopCommand.Execute(null);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ExternalToolRunStatus.Stopped, run.Status);
        Assert.Equal(TransferStatus.Cancelled, (await jobs.GetAsync(run.Id))!.Status);
    }
}
