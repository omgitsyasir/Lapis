using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.Launcher.Services.Custom.TreeHash;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// This computer's games: which folders are games, how they're bound and reconciled beside the server's, the
/// background tree hashes, and the coordinator that runs the providers.
/// </summary>
public sealed class LibraryProviderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-library-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSettings _settings = new();
    private readonly ServiceProvider _services;
    private readonly IDbContextFactory<LapisRecordsContext> _contexts;
    private readonly GameRecordStore _store;
    private readonly LapisStore _lapis;
    private readonly LocalLibrarySettings _local;
    private readonly LapisDevice _device;
    private readonly LocalFolderProvider _provider;

    public LibraryProviderTests()
    {
        Directory.CreateDirectory(Games);
        _services = new ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")).BuildServiceProvider();
        _contexts = _services.GetRequiredService<IDbContextFactory<LapisRecordsContext>>();
        _store = _services.GetRequiredService<GameRecordStore>();
        _store.MigrateAsync().GetAwaiter().GetResult();
        _lapis = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _local = new LocalLibrarySettings(_lapis);
        _device = new LapisDevice(_lapis);
        _settings.CurrentValue.Games.InstallDirectories = [Games];
        _provider = new LocalFolderProvider(_contexts, _local, _settings, _device);
    }

    private string Games => Path.Combine(_folder, "Games");

    public void Dispose()
    {
        _services.Dispose();
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string GameFolder(string name, params (string Path, string Content)[] files)
    {
        var folder = Path.Combine(Games, name);
        Directory.CreateDirectory(folder);

        foreach (var (path, content) in files)
        {
            var full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        return folder;
    }

    private const string PackerManifest = """
        {
          "schema": 1, "appId": 4000, "title": "Garry's Mod",
          "saves": [
            { "path": "{installDir}/garrysmod/save", "windows": true, "linux": true, "note": "Saves" },
            { "path": "{installDir}/garrysmod/cfg", "kind": "config" }
          ]
        }
        """;

    [Fact]
    public async Task A_folder_a_source_put_a_game_into_is_that_game_without_a_manifest()
    {
        // Data files only: no programs, so the scan alone wouldn't even offer it as a candidate
        var folder = GameFolder("Portal 2", ("portal2/pak01_dir.vpk", "x"));
        _local.Acquired(folder, "steam:620", "Portal 2");

        await _provider.SyncAsync(LibrarySyncReason.Install);

        var record = await _store.FindByCanonicalIdAsync("steam:620");
        Assert.NotNull(record);
        Assert.Equal("Portal 2", record!.Title);
        Assert.True(LocalFolderScanner.SameFolder(folder, record.BaseLayer!.RootPath));
        Assert.Empty(_provider.Candidates);
    }

    [Fact]
    public async Task A_sources_title_beats_one_guessed_from_a_plain_folder()
    {
        var folder = GameFolder("2a9f0c1d", ("bin/win64/Game-Win64-Shipping.exe", ""));
        _local.Acquired(folder, "steam:1145360", "Hades");

        await _provider.SyncAsync(LibrarySyncReason.Install);

        var record = await _store.FindByCanonicalIdAsync("steam:1145360");
        Assert.Equal("Hades", record!.Title);
    }

    [Fact]
    public void What_a_folder_says_about_itself_beats_what_a_source_said()
    {
        var folder = GameFolder("Described", ("lapis_manifest.json", PackerManifest));
        _local.Acquired(folder, "steam:1", "Something Else");

        var finding = LocalFolderProvider.WithAcquisition(LocalFolderScanner.Inspect(folder)!, _local.Current);

        Assert.Equal("steam:4000", finding.StoreIdentity!.ToString());
        Assert.Equal("Garry's Mod", finding.Title);

        // A local id from a source isn't a store identity: the folder keeps its own
        var plain = GameFolder("Plain", ("Plain.exe", ""));
        _local.Acquired(plain, "local:plain", "Plain Game");
        Assert.Null(LocalFolderProvider.WithAcquisition(LocalFolderScanner.Inspect(plain)!, _local.Current).StoreIdentity);
    }

    [Fact]
    public void A_record_opens_as_its_own_game_or_its_game_on_the_active_server()
    {
        var local = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "steam:620" };
        local.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.Local, Scope = "device", ExternalKey = "c:/games/portal 2" });
        Assert.Equal(local.Id, RecordLibrary.LibraryGameId(local, "server-a"));

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var served = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "steam:620" };
        served.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "server-a", ExternalKey = first.ToString() });
        served.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "server-b", ExternalKey = second.ToString() });

        Assert.Equal(second, RecordLibrary.LibraryGameId(served, "server-b"));
        Assert.Equal(first, RecordLibrary.LibraryGameId(served, "server-c"));
    }

    [Fact]
    public void FoldersAreRecognisedStrongestFirst()
    {
        var packed = GameFolder("Packed", (".lapispacker/lapis.json", """{ "servers": { "http://s": { "gameId": "6f9619ff-8b86-d011-b42d-00cf4fc964ff" } } }"""), ("game.exe", ""));
        var described = GameFolder("Described", ("lapis_manifest.json", PackerManifest));
        var installed = GameFolder("Installed");
        var launcherId = Guid.NewGuid();
        ManifestHelper.Write(new ManifestGame { Id = launcherId, Title = "Installed Title" }, installed);
        var plain = GameFolder("Plain", ("bin/Plain.exe", ""), ("unins000.exe", ""));

        Assert.Equal(LocalFolderKind.LapisPacker, LocalFolderScanner.Inspect(packed)!.Kind);

        var lapisManifest = LocalFolderScanner.Inspect(described)!;
        Assert.Equal(LocalFolderKind.LapisManifest, lapisManifest.Kind);
        Assert.Equal("Garry's Mod", lapisManifest.Title);
        Assert.Equal("steam:4000", lapisManifest.StoreIdentity!.ToString());
        Assert.Equal("Windows, Linux", Assert.Single(lapisManifest.SavePaths).Platforms);
        Assert.Equal("{installDir}/garrysmod/cfg", Assert.Single(lapisManifest.ConfigPaths).Path);

        var launcher = LocalFolderScanner.Inspect(installed)!;
        Assert.Equal(LocalFolderKind.LauncherManifest, launcher.Kind);
        Assert.Equal("Installed Title", launcher.Title);
        Assert.Equal(launcherId, launcher.LauncherGameId);

        var candidate = LocalFolderScanner.Inspect(plain)!;
        Assert.Equal(LocalFolderKind.Plain, candidate.Kind);
        Assert.Equal(1, candidate.ExecutableCount);   // The uninstaller doesn't count
    }

    [Fact]
    public void FoldersWithoutAGameAreNotFindings()
    {
        GameFolder("Empty");
        GameFolder("Tools", ("unins000.exe", ""), ("vcredist_x64.exe", ""), ("readme.txt", ""));
        GameFolder(".hidden", ("game.exe", ""));
        GameFolder("Real", ("Real.exe", ""));

        Assert.Equal(["Real"], LocalFolderScanner.ScanRoot(Games).Select(f => Path.GetFileName(f.Folder)));
        Assert.Empty(LocalFolderScanner.ScanRoot(Path.Combine(_folder, "missing")));
    }

    [Fact]
    public void AFolderKeyIgnoresTrailingSeparatorsAndOnWindowsCase()
    {
        var folder = GameFolder("Case");

        Assert.Equal(LocalFolderScanner.FolderKey(folder), LocalFolderScanner.FolderKey(folder + Path.DirectorySeparatorChar));
        Assert.DoesNotContain('\\', LocalFolderScanner.FolderKey(folder));

        if (OperatingSystem.IsWindows())
            Assert.True(LocalFolderScanner.SameFolder(folder, folder.ToUpperInvariant()));
    }

    [Fact]
    public async Task RecognisedFoldersBecomeRecordsAndPlainOnesWaitForThePlayer()
    {
        var described = GameFolder("Described", ("lapis_manifest.json", PackerManifest));
        var plain = GameFolder("Plain", ("Plain.exe", ""));

        var result = await _provider.SyncAsync(LibrarySyncReason.Manual);

        Assert.Equal(1, result.Created);
        var record = Assert.Single(await _store.ListAsync());
        Assert.Equal("Garry's Mod", record.Title);
        Assert.Equal("steam:4000", record.CanonicalId);
        Assert.True(LocalFolderScanner.SameFolder(described, record.BaseLayer!.RootPath));
        Assert.Null(record.BaseLayer.TreeHash);
        var binding = Assert.Single(record.SourceBindings);
        Assert.Equal((SourceProviders.Local, _device.DeviceId.ToString("D"), LocalFolderScanner.FolderKey(described)), (binding.Provider, binding.Scope, binding.ExternalKey));
        Assert.All(record.SavePaths.Concat<GamePathEntry>(record.ConfigPaths), p => Assert.Equal(PathSources.LapisPacker, p.Source));
        Assert.Equal([plain], _provider.Candidates.Select(c => c.Folder));

        var again = await _provider.SyncAsync(LibrarySyncReason.Manual);
        Assert.Equal((0, 1), (again.Created + again.Updated, again.Unchanged));
    }

    [Fact]
    public async Task ConfirmingAPlainFolderAddsItAndIgnoringItTakesItAway()
    {
        var plain = GameFolder("Plain Game", ("Plain.exe", ""));
        await _provider.SyncAsync(LibrarySyncReason.Manual);
        Assert.Empty(await _store.ListAsync());

        _local.Include(plain);
        await _provider.SyncAsync(LibrarySyncReason.SettingsChanged);

        var record = Assert.Single(await _store.ListAsync());
        Assert.Equal("Plain Game", record.Title);
        Assert.Equal("local:plain-game", record.CanonicalId);
        Assert.Empty(_provider.Candidates);

        _local.Ignore(plain);
        await _provider.SyncAsync(LibrarySyncReason.SettingsChanged);

        Assert.Empty(await _store.ListAsync());
        Assert.Empty(_provider.Candidates);
    }

    [Fact]
    public async Task ExtraLibraryFoldersAreScannedToo()
    {
        var extra = Path.Combine(_folder, "Elsewhere");
        Directory.CreateDirectory(Path.Combine(extra, "Other"));
        File.WriteAllText(Path.Combine(extra, "Other", LapisPackerManifest.FileName), """{ "title": "Other Game" }""");

        _local.AddRoot(extra);
        await _provider.SyncAsync(LibrarySyncReason.SettingsChanged);

        Assert.Equal("Other Game", Assert.Single(await _store.ListAsync()).Title);
        Assert.Equal(2, _provider.Roots().Count);
    }

    [Fact]
    public async Task AFolderTheServerInstalledIsLeftToTheServer()
    {
        var folder = GameFolder("Served", ("lapis_manifest.json", """{ "title": "Served Locally" }"""));
        var server = await ServerRecordAsync("Served", folder);

        var result = await _provider.SyncAsync(LibrarySyncReason.Manual);

        Assert.Equal(0, result.Created);
        var record = Assert.Single(await _store.ListAsync());
        Assert.Equal(server, record.Id);
        Assert.Equal("Served", record.Title);
        Assert.All(record.SourceBindings, b => Assert.Equal(SourceProviders.LapisServer, b.Provider));
    }

    [Fact]
    public async Task AFolderFoundBeforeTheServerInstalledItFollowsTheServersRecord()
    {
        var folder = GameFolder("Early", ("lapis_manifest.json", """{ "title": "Early Bird" }"""));
        await _provider.SyncAsync(LibrarySyncReason.Manual);
        var local = Assert.Single(await _store.ListAsync());
        var session = await _store.StartLocalPlaySessionAsync(local.Id, null);

        var server = await ServerRecordAsync("Early (server)", folder);
        await _provider.SyncAsync(LibrarySyncReason.Install);

        var record = Assert.Single(await _store.ListAsync());
        Assert.Equal(server, record.Id);
        Assert.Contains(record.SourceBindings, b => b.Provider == SourceProviders.Local);
        Assert.Equal(session, Assert.Single(await _store.ListLocalPlaySessionsAsync(server)).Id);
    }

    [Fact]
    public async Task AStoreIdLinksToTheServersRecordWithoutMovingItsInstall()
    {
        var serverInstall = GameFolder("ServerCopy");
        var server = await ServerRecordAsync("Garry's Mod", serverInstall, GameIdentity.ForSteam("4000"));
        GameFolder("LocalCopy", ("lapis_manifest.json", PackerManifest));

        await _provider.SyncAsync(LibrarySyncReason.Manual);

        var record = Assert.Single(await _store.ListAsync());
        Assert.Equal(server, record.Id);
        Assert.Equal(2, record.SourceBindings.Count);
        Assert.True(LocalFolderScanner.SameFolder(serverInstall, record.BaseLayer!.RootPath));
    }

    [Fact]
    public async Task AFolderThatsGoneLosesItsBaseLayerButKeepsItsRecord()
    {
        var folder = GameFolder("Doomed", ("lapis_manifest.json", """{ "title": "Doomed" }"""));
        await _provider.SyncAsync(LibrarySyncReason.Manual);

        Directory.Delete(folder, recursive: true);
        await _provider.SyncAsync(LibrarySyncReason.Uninstall);

        var record = Assert.Single(await _store.ListAsync());
        Assert.Null(record.BaseLayer);
    }

    [Fact]
    public async Task AMissingDriveLeavesItsGamesAlone()
    {
        var folder = GameFolder("Removable", ("lapis_manifest.json", """{ "title": "Removable" }"""));
        await _provider.SyncAsync(LibrarySyncReason.Manual);

        Directory.Delete(Games, recursive: true);   // the whole install directory, as an unplugged drive
        await _provider.SyncAsync(LibrarySyncReason.Manual);

        Assert.True(LocalFolderScanner.SameFolder(folder, Assert.Single(await _store.ListAsync()).BaseLayer!.RootPath));
    }

    [Fact]
    public async Task TheQueueHashesBaseLayersThatHaveNoHash()
    {
        GameFolder("Hashed", ("lapis_manifest.json", """{ "title": "Hashed" }"""), ("data.bin", "abc"));
        await _provider.SyncAsync(LibrarySyncReason.Manual);
        var queue = new TreeHashQueue(_store, new TreeHashService(), _services, NullLogger<TreeHashQueue>.Instance);

        Assert.Equal(1, await queue.RunOnceAsync());
        Assert.StartsWith("tree:blake3:", Assert.Single(await _store.ListAsync()).BaseLayer!.TreeHash);
        Assert.Equal(0, await queue.RunOnceAsync());
        Assert.False(File.Exists(Path.Combine(Games, "Hashed", LapisTreeSpec.TreeFileName)));
    }

    [Fact]
    public async Task TheCoordinatorRunsEveryProviderInOrderPastOneThatFails()
    {
        var calls = new List<string>();
        var providers = new ILibraryProvider[]
        {
            new FakeProvider("first", calls, fail: true),
            new FakeProvider("unavailable", calls, state: LibraryProviderState.Unavailable),
            new FakeProvider("last", calls),
        };
        using var coordinator = new LibrarySyncCoordinator(_services, _store, providers, NullLogger<LibrarySyncCoordinator>.Instance);
        LibrarySyncResult? raised = null;
        coordinator.Synced += r => raised = r;

        var result = await coordinator.SyncNowAsync(LibrarySyncReason.Manual);

        Assert.Equal(["first", "last"], calls);
        Assert.Equal(1, result.Created);
        Assert.Equal(result, raised);
    }

    [Fact]
    public async Task RequestsMadeDuringASyncBecomeOneMoreSync()
    {
        var calls = new List<string>();
        var slow = new FakeProvider("slow", calls) { Delay = TimeSpan.FromMilliseconds(300) };
        using var coordinator = new LibrarySyncCoordinator(_services, _store, [slow], NullLogger<LibrarySyncCoordinator>.Instance);
        var done = new SemaphoreSlim(0);
        coordinator.Synced += _ => done.Release();

        coordinator.Request(LibrarySyncReason.Startup);
        await Task.Delay(100);
        coordinator.Request(LibrarySyncReason.Install);
        coordinator.Request(LibrarySyncReason.Uninstall);
        coordinator.Request(LibrarySyncReason.SignIn);

        Assert.True(await done.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(await done.WaitAsync(TimeSpan.FromSeconds(10)));
        await Task.Delay(500);

        Assert.Equal(2, calls.Count);
    }

    /// <summary>A record the server adopted: bound to a server game, installed at <paramref name="folder"/>.</summary>
    private async Task<Guid> ServerRecordAsync(string title, string folder, GameIdentity? identity = null)
    {
        await using var context = await _contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var resolved = await RecordReconciler.ResolveAsync(context, new BindingKey(SourceProviders.LapisServer, "http://server.lan", Guid.NewGuid().ToString("D")), title, null, identity, now);
        RecordReconciler.ApplyBaseLayer(context, resolved.Record, folder, "1.0", null, now);
        await RecordReconciler.SaveAsync(context, resolved, now);
        return resolved.Record.Id;
    }

    private sealed class FakeSettings : ISettingsProvider
    {
        public Lapis.SDK.Models.Settings CurrentValue { get; } = new();

        public void Update(System.Action<Lapis.SDK.Models.Settings> patch) => patch(CurrentValue);
    }

    private sealed class FakeProvider(string name, List<string> calls, bool fail = false, LibraryProviderState state = LibraryProviderState.Ready) : ILibraryProvider
    {
        public TimeSpan Delay { get; init; }
        public string Provider => name;
        public string Scope => "";
        public string DisplayName => name;
        public LibraryProviderState State => state;
        public LibraryProviderCapabilities Capabilities => LibraryProviderCapabilities.None;
        public event EventHandler? StateChanged { add { } remove { } }

        public async Task<LibrarySyncResult> SyncAsync(LibrarySyncReason reason, CancellationToken cancellationToken = default)
        {
            lock (calls)
                calls.Add(name);

            await Task.Delay(Delay, cancellationToken);

            if (fail)
                throw new InvalidOperationException("broken provider");

            return LibrarySyncResult.For(RecordOutcome.Created);
        }
    }
}
