using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Records;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>External tools (Settings → Sources): placeholders, argument splitting, the store and real runs.</summary>
public sealed class ExternalToolTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-tools-" + Guid.NewGuid().ToString("N"));
    private readonly LapisStore _store;
    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _records;

    public ExternalToolTests()
    {
        Directory.CreateDirectory(_folder);

        // records.db, as the launcher has it: transfer jobs and the key/value store in one file
        var records = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(
            new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")));
        _records = records;
        var store = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<GameRecordStore>(records);
        _store = new LapisStore(store.DatabasePath, store.EnsureMigrated);
    }

    private Lapis.Launcher.Core.Acquisition.ITransferJobStore Jobs()
        => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Lapis.Launcher.Core.Acquisition.ITransferJobStore>(_records);

    public void Dispose()
    {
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

    [Fact]
    public void Runs_kept_by_an_older_launcher_move_to_transfer_jobs_once()
    {
        var tool = EchoTool();
        _store.Set(ExternalToolRunHistory.Key, System.Text.Json.JsonSerializer.Serialize(
            new[] { new { id = Guid.NewGuid(), tool, appId = 620, title = "Portal 2", installRoot = _folder, startedAt = DateTime.Now, status = "Running", progress = 40.0, log = new[] { "40%" } } },
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        var history = new ExternalToolRunHistory(Jobs(), _store);
        var run = Assert.Single(history.Load());

        Assert.Equal("Portal 2", run.Title);
        Assert.Equal(40, run.Progress);
        Assert.Null(_store.Get(ExternalToolRunHistory.Key));

        var job = Assert.Single(Jobs().ListAsync(Lapis.Launcher.Core.Acquisition.TransferKind.ToolRun).GetAwaiter().GetResult());
        Assert.Equal("steam:620", job.CatalogKey.ToString());
        Assert.Equal(tool.Name, job.SourceLabel);
        Assert.Single(history.Load());
    }

    [Fact]
    public void Arguments_split_like_a_command_line()
    {
        Assert.Equal(["a", "b c", "d\"e", ""], ExternalToolArguments.Split("a \"b c\" d\\\"e \"\""));
        Assert.Empty(ExternalToolArguments.Split("   "));
        Assert.NotNull(ExternalToolArguments.SplitProblem("--dir \"unclosed"));
        Assert.Null(ExternalToolArguments.SplitProblem("--dir \"closed\" \\\"literal"));
    }

    [Fact]
    public void A_title_with_spaces_and_quotes_stays_one_argument()
    {
        var context = new ExternalToolContext(620, "Portal 2: \"Deluxe\" & More", Path.Combine(_folder, "Games"));

        var arguments = ExternalToolArguments.Expand("--app {appId} --title {title} --out \"{installDir}\"", context);

        Assert.Equal(["--app", "620", "--title", "Portal 2: \"Deluxe\" & More", "--out", context.InstallDir], arguments);
        Assert.Equal(Path.Combine(_folder, "Games", "Portal 2 Deluxe & More"), context.InstallDir);
    }

    [Theory]
    [InlineData("Portal 2", "Portal 2")]
    [InlineData("  Who? What: <Why>  ", "Who What Why")]
    [InlineData("...", "app-7")]
    [InlineData("Trailing.", "Trailing")]
    public void Titles_become_safe_folder_names(string title, string expected)
        => Assert.Equal(expected, ExternalToolArguments.SafeFolderName(title, 7));

    [Theory]
    [InlineData("Downloading... 42%", 42.0)]
    [InlineData("progress 12.5 % then 99.9%", 99.9)]
    [InlineData("chunk 3/10 (30,5%)", 30.5)]
    [InlineData("150% done", null)]
    [InlineData("no numbers", null)]
    public void Progress_is_read_from_percentages(string line, double? expected)
        => Assert.Equal(expected, ExternalToolRunner.ReadProgress(line));

    [Fact]
    public void A_tool_needs_a_name_a_program_and_closed_quotes()
    {
        Assert.NotNull(new ExternalTool { Command = "x" }.Problem());
        Assert.NotNull(new ExternalTool { Name = "x" }.Problem());
        Assert.NotNull(new ExternalTool { Name = "x", Command = Path.Combine(_folder, "missing.exe") }.Problem());
        Assert.NotNull(new ExternalTool { Name = "x", Command = "tool", Arguments = "\"open" }.Problem());
        Assert.Null(new ExternalTool { Name = "x", Command = "tool", Arguments = "{appId}" }.Problem());
    }

    [Fact]
    public void Scripts_run_through_their_interpreter_and_get_the_lapis_variables()
    {
        var context = new ExternalToolContext(10, "Game", _folder);
        var info = ExternalToolRunner.StartInfo(new ExternalTool { Name = "s", Command = "C:\\tools\\get.ps1", Arguments = "{appId}" }, context);

        Assert.Equal(OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh", info.FileName);
        Assert.Equal(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "C:\\tools\\get.ps1", "10"], info.ArgumentList);
        Assert.Equal("10", info.Environment["LAPIS_APP_ID"]);
        Assert.Equal(context.InstallDir, info.Environment["LAPIS_INSTALL_DIR"]);
        Assert.Equal(context.InstallDir, info.WorkingDirectory);
    }

    [Fact]
    public void The_store_keeps_tools_in_order_and_offers_only_usable_enabled_ones()
    {
        var tools = new ExternalToolStore(_store);
        var a = tools.Save(new ExternalTool { Name = "A", Command = "a" });
        var b = tools.Save(new ExternalTool { Name = "B", Command = "b", Enabled = false });
        tools.Save(new ExternalTool { Name = "C", Command = "" });

        tools.Save(a with { Name = "A2" });

        Assert.Equal(["A2", "B", "C"], tools.List().Select(t => t.Name));
        Assert.Equal(["A2"], tools.Available().Select(t => t.Name));

        Assert.True(tools.Remove(b.Id));
        Assert.Equal(["A2", "C"], new ExternalToolStore(_store).List().Select(t => t.Name));
    }

    [Theory]
    [InlineData(0, ExternalToolRunStatus.Succeeded)]
    [InlineData(3, ExternalToolRunStatus.Failed)]
    public async Task A_run_streams_output_reads_progress_and_makes_the_install_root_a_library_folder(int exitCode, ExternalToolRunStatus expected)
    {
        var settings = new LocalLibrarySettings(_store);
        var runner = new ExternalToolRunner(settings) { Dispatch = action => { lock (this) action(); } };
        var root = Path.Combine(_folder, "Installs");

        var tool = OperatingSystem.IsWindows()
            ? new ExternalTool { Name = "Echo", Command = "cmd.exe", Arguments = $"/c echo fetching {{appId}} 40% & echo done & exit {exitCode}" }
            : new ExternalTool { Name = "Echo", Command = "/bin/sh", Arguments = $"-c \"echo fetching {{appId}} 40%; echo done; exit {exitCode}\"" };

        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += run => finished.TrySetResult(run);

        var started = runner.Start(tool, new ExternalToolContext(620, "Portal 2", root));
        var run = await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Same(started, run);
        Assert.Same(run, Assert.Single(runner.Runs));
        Assert.Equal(expected, run.Status);
        Assert.Equal(exitCode, run.ExitCode);
        Assert.True(Directory.Exists(Path.Combine(root, "Portal 2")));
        Assert.Contains(run.Log, l => l.Contains("fetching 620"));
        Assert.Equal(exitCode == 0 ? 100 : 40, run.Progress);
        Assert.Contains(settings.Current.ExtraRoots, r => LocalFolderScanner.SameFolder(r, root));

        // The tool wrote nothing into the game's folder: not a game, and the run says where it looked
        Assert.False(run.AddedToLibrary);
        Assert.Empty(settings.Current.Acquisitions);

        if (exitCode == 0)
        {
            Assert.Equal("DONE · NOTHING IN THE GAME'S FOLDER", run.StatusText);
            Assert.True(run.HasError);
            Assert.Contains("nothing is in", run.ErrorText);
        }
    }

    private static ExternalTool EchoTool(int exitCode = 0) => OperatingSystem.IsWindows()
        ? new ExternalTool { Name = "Lapis Depot", Command = "cmd.exe", Arguments = $"/c echo Manifest not found for AppID {{appId}} & exit {exitCode}" }
        : new ExternalTool { Name = "Lapis Depot", Command = "/bin/sh", Arguments = $"-c \"echo Manifest not found for AppID {{appId}}; exit {exitCode}\"" };

    [Fact]
    public void A_run_shows_the_game_title_with_the_tool_as_its_source()
    {
        var run = new ExternalToolRun(EchoTool(), new ExternalToolContext(620, "Portal 2", _folder), _ => { });

        Assert.Equal("Portal 2", run.Title);
        Assert.Equal("Lapis Depot", run.SourceLabel);
        Assert.False(run.CanRetry); // no runner to start it again
    }

    [Fact]
    public async Task A_failed_run_says_why_and_retry_starts_it_again_in_its_place()
    {
        var runner = new ExternalToolRunner(new LocalLibrarySettings(_store)) { Dispatch = action => { lock (this) action(); } };
        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += run => finished.TrySetResult(run);

        var failed = runner.Start(EchoTool(exitCode: 2), new ExternalToolContext(620, "Portal 2", Path.Combine(_folder, "Installs")));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(failed.HasError);
        Assert.True(failed.CanRetry);
        Assert.Equal("Retry", failed.RetryLabel);
        Assert.Equal("Lapis Depot failed (exit 2): Manifest not found for AppID 620", failed.ErrorText);

        finished = new TaskCompletionSource<ExternalToolRun>();
        var again = runner.Retry(failed)!;
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotSame(failed, again);
        Assert.Same(again, Assert.Single(runner.Runs));
        Assert.Equal(failed.Context, again.Context);
        Assert.Same(again, runner.LatestFor(620));
    }

    [Fact]
    public async Task Runs_outlive_the_launcher_and_one_it_closed_under_can_be_resumed()
    {
        var history = new ExternalToolRunHistory(Jobs(), _store);
        var settings = new LocalLibrarySettings(_store);
        var context = new ExternalToolContext(620, "Portal 2", Path.Combine(_folder, "Installs"));

        // A finished run, saved as the runner goes
        var runner = new ExternalToolRunner(settings, history: history) { Dispatch = action => { lock (this) action(); } };
        var finished = new TaskCompletionSource<ExternalToolRun>();
        runner.Finished += run => finished.TrySetResult(run);
        runner.Start(EchoTool(exitCode: 1), context);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var restored = Assert.Single(new ExternalToolRunner(settings, history: history).Runs);
        Assert.Equal(ExternalToolRunStatus.Failed, restored.Status);
        Assert.Equal("Portal 2", restored.Title);
        Assert.Contains(restored.Log, l => l.Contains("Manifest not found"));

        // One still running when the launcher closed comes back interrupted, to resume
        var running = new ExternalToolRun(EchoTool(), context, _ => { }) { Progress = 40 };
        running.Append("Downloading depot 621 40%");
        history.Save([running]);

        var interrupted = Assert.Single(new ExternalToolRunner(settings, history: history).Runs);
        Assert.Equal(running.Id, interrupted.Id);
        Assert.Equal(ExternalToolRunStatus.Interrupted, interrupted.Status);
        Assert.Equal(40, interrupted.Progress);
        Assert.True(interrupted.HasError);
        Assert.True(interrupted.CanRetry);
        Assert.Equal("Resume", interrupted.RetryLabel);
    }

    [Fact]
    public void The_history_keeps_the_newest_runs_and_the_end_of_their_output()
    {
        var history = new ExternalToolRunHistory(Jobs(), _store);
        var runs = Enumerable.Range(0, ExternalToolRunHistory.MaxRuns + 5)
            .Select(i => new ExternalToolRun(EchoTool(), new ExternalToolContext(i + 1, $"Game {i}", _folder), _ => { }))
            .ToList();

        for (var i = 0; i < 80; i++)
            runs[0].Append($"line {i}");

        history.Save(runs);

        var saved = history.Load();
        Assert.Equal(ExternalToolRunHistory.MaxRuns, saved.Count);
        Assert.Equal("Game 0", saved[0].Title);
        Assert.Equal(ExternalToolRunHistory.KeptLogLines, saved[0].Log.Count);
        Assert.Equal("line 79", saved[0].Log[^1]);
    }

    [Fact]
    public void A_finished_runs_folder_becomes_its_steam_game_when_the_tool_left_something_there()
    {
        var settings = new LocalLibrarySettings(_store);
        var runner = new ExternalToolRunner(settings);
        var context = new ExternalToolContext(620, "Portal 2", Path.Combine(_folder, "Installs"));

        Directory.CreateDirectory(context.InstallDir);
        Assert.False(runner.RegisterAcquisition(context));

        File.WriteAllText(Path.Combine(context.InstallDir, "portal2.exe"), "");
        Assert.True(runner.RegisterAcquisition(context));

        var acquired = settings.Current.AcquisitionOf(context.InstallDir)!;
        Assert.Equal("steam:620", acquired.CanonicalId);
        Assert.Equal("Portal 2", acquired.Title);
        Assert.Contains(settings.Current.IncludedFolders, f => LocalFolderScanner.SameFolder(f, context.InstallDir));

        // Again (a re-download): one entry, not two
        Assert.True(runner.RegisterAcquisition(context));
        Assert.Single(settings.Current.Acquisitions);
    }

    [Fact]
    public async Task A_program_that_cant_start_fails_the_run_without_throwing()
    {
        var runner = new ExternalToolRunner(new LocalLibrarySettings(_store)) { Dispatch = action => action() };

        var run = runner.Start(new ExternalTool { Name = "Missing", Command = "lapis-no-such-program-" + Guid.NewGuid().ToString("N") }, new ExternalToolContext(1, "X", _folder));
        await Task.Yield();

        Assert.Equal(ExternalToolRunStatus.Failed, run.Status);
        Assert.NotEmpty(run.Log);
    }

    [Fact]
    public void The_install_folder_is_the_chosen_one_then_the_first_install_directory()
    {
        var settings = new LocalLibrarySettings(_store);
        Assert.Equal("D:\\Games", settings.InstallDirectory(["D:\\Games", "E:\\More"]));

        settings.SetDefaultInstallDirectory(Path.Combine(_folder, "Chosen"));
        Assert.Equal(Path.Combine(_folder, "Chosen"), settings.InstallDirectory(["D:\\Games"]));

        settings.SetDefaultInstallDirectory("  ");
        Assert.Null(settings.Current.DefaultInstallDirectory);
        Assert.False(string.IsNullOrEmpty(settings.InstallDirectory(null)));
    }
}
