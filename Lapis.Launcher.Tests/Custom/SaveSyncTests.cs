using Lapis.Launcher.Core.Saves;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Saves.Sync;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Lapis.SDK.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;
using ManifestSavePath = Lapis.SDK.Models.Manifest.SavePath;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// Save sync beyond the server: snapshots in a folder, packing and restoring in the SDK's format, and the
/// coordinator's newest-wins rules around launches.
/// </summary>
public sealed class SaveSyncTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-saves-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;
    private readonly IDbContextFactory<LapisRecordsContext> _contexts;
    private readonly GameRecordStore _records;
    private readonly LapisStore _lapis;
    private readonly LapisDevice _device;
    private readonly LocalSaveFolderSettings _folderSettings;
    private readonly LocalFolderSync _folderSync;
    private readonly SaveArchiveService _archives;

    public SaveSyncTests()
    {
        Directory.CreateDirectory(_folder);
        _services = new ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")).BuildServiceProvider();
        _contexts = _services.GetRequiredService<IDbContextFactory<LapisRecordsContext>>();
        _records = _services.GetRequiredService<GameRecordStore>();
        _records.MigrateAsync().GetAwaiter().GetResult();
        _lapis = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _device = new LapisDevice(_lapis);
        _folderSettings = new LocalSaveFolderSettings(_lapis);
        _folderSettings.Save(new LocalSaveFolderOptions { Root = Path.Combine(_folder, "Backups"), Keep = 3 });
        _folderSync = new LocalFolderSync(_folderSettings, _device);
        _archives = new SaveArchiveService(new SaveClient(null!, new FakeSettings(), null!, NullLogger<SaveClient>.Instance));
    }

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

    private string Install => Path.Combine(_folder, "Games", "Saver");
    private string SaveFile => Path.Combine(Install, "saves", "slot1.sav");

    private SaveSyncCoordinator Coordinator(params ISaveSyncProvider[] providers)
        => new(_records, _archives, providers.Length == 0 ? [_folderSync] : providers, _lapis, _services, NullLogger<SaveSyncCoordinator>.Instance)
        {
            ConflictRoot = Path.Combine(_folder, "Conflicts"),
            ProviderTimeout = TimeSpan.FromSeconds(10),
        };

    /// <summary>A record-only game at <see cref="Install"/>, with a manifest whose save path is <c>saves/</c>.</summary>
    private async Task<GameRecord> GameAsync(string? save = "level 1")
    {
        Directory.CreateDirectory(Path.Combine(Install, "saves"));

        if (save != null)
            File.WriteAllText(SaveFile, save);

        await using var context = await _contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var key = new BindingKey(SourceProviders.Local, "device", "saver");
        var resolved = await RecordReconciler.ResolveAsync(context, key, "Saver", null, null, now);
        RecordReconciler.ApplyBaseLayer(context, resolved.Record, Install, null, null, now);
        await RecordReconciler.SaveAsync(context, resolved, now);

        var manifest = new ManifestGame { Id = resolved.Record.Id, Title = "Saver" };
        manifest.SavePaths.Add(new ManifestSavePath
        {
            Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Type = SavePathType.File,
            Path = "saves",
            WorkingDirectory = "{InstallDir}",
            Platforms = RuntimePlatform.Windows | RuntimePlatform.Linux | RuntimePlatform.macOS,
        });
        ManifestHelper.Write(manifest, Install);

        return (await _records.GetAsync(resolved.Record.Id))!;
    }

    /// <summary>Another computer's snapshot of the game, holding <paramref name="save"/>, taken at <paramref name="savedOn"/>.</summary>
    private async Task OtherComputerSavesAsync(GameRecord record, string save, DateTime savedOn)
    {
        var original = File.ReadAllText(SaveFile);
        var originalTime = File.GetLastWriteTimeUtc(SaveFile);
        File.WriteAllText(SaveFile, save);

        var target = (await Coordinator().ResolveAsync(record.Id))!;
        var archive = Path.Combine(_folder, "other.zip");
        await _archives.PackAsync(target, archive);

        var otherDevice = new LapisDevice(new LapisStore(Path.Combine(_folder, "other-lapis.db")));
        await new LocalFolderSync(_folderSettings, otherDevice).UploadAsync(target, archive, savedOn, CancellationToken.None);

        File.WriteAllText(SaveFile, original);
        File.SetLastWriteTimeUtc(SaveFile, originalTime);
    }

    [Fact]
    public async Task SnapshotsAreNamedByTimeAndDeviceAndTheOldestArePruned()
    {
        var record = await GameAsync();
        var target = (await Coordinator().ResolveAsync(record.Id))!;
        var archive = Path.Combine(_folder, "a.zip");
        await _archives.PackAsync(target, archive);
        var start = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 5; i++)
            await _folderSync.UploadAsync(target, archive, start.AddMinutes(i), CancellationToken.None);

        File.WriteAllText(Path.Combine(_folderSettings.Root, target.FolderName, "stray.zip"), "");

        var snapshots = _folderSync.List(target);

        Assert.Equal(3, snapshots.Count);
        Assert.Equal(start.AddMinutes(4), snapshots[0].SavedOn);
        Assert.Equal(_device.DeviceId.ToString("D"), snapshots[0].DeviceId);
        Assert.Equal($"20261201T100400000Z-{_device.DeviceId:D}.zip", snapshots[0].Id);
        Assert.DoesNotContain(':', target.FolderName);
    }

    [Fact]
    public async Task TheFolderIsUnavailableWhenOffOrItsDriveIsMissing()
    {
        var record = await GameAsync();
        var target = (await Coordinator().ResolveAsync(record.Id))!;

        Assert.True(_folderSync.IsAvailable(target));

        _folderSettings.Save(new LocalSaveFolderOptions { Root = Path.Combine(_folder, "Unplugged", "Drive", "Saves") });
        Assert.False(_folderSync.IsAvailable(target));

        _folderSettings.Save(new LocalSaveFolderOptions { Enabled = false });
        Assert.False(_folderSync.IsAvailable(target));
    }

    [Fact]
    public async Task PackedSavesAreFingerprintedByContentWithTheirFilesTimes()
    {
        var record = await GameAsync();
        var target = (await Coordinator().ResolveAsync(record.Id))!;
        var written = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(SaveFile, written);

        var first = (await _archives.PackAsync(target, Path.Combine(_folder, "1.zip")))!;
        var same = (await _archives.PackAsync(target, Path.Combine(_folder, "2.zip")))!;
        File.WriteAllText(SaveFile, "level 2");
        var changed = (await _archives.PackAsync(target, Path.Combine(_folder, "3.zip")))!;

        Assert.Equal(1, first.FileCount);
        Assert.Equal(first.Fingerprint, same.Fingerprint);
        Assert.NotEqual(first.Fingerprint, changed.Fingerprint);
        Assert.NotNull(first.NewestFile);
        Assert.InRange(first.NewestFile!.Value, written.AddSeconds(-2), written.AddSeconds(2));   // zip times hold 2 s steps

        File.Delete(SaveFile);
        Assert.Null(await _archives.PackAsync(target, Path.Combine(_folder, "4.zip")));
    }

    [Fact]
    public async Task ExitBacksUpOnlyAChangedSave()
    {
        var record = await GameAsync();
        var coordinator = Coordinator();

        Assert.Equal(SaveSyncOutcome.BackedUp, await coordinator.BackUpAsync(record.Id));
        Assert.Equal(SaveSyncOutcome.UpToDate, await coordinator.BackUpAsync(record.Id));

        File.WriteAllText(SaveFile, "level 2");
        Assert.Equal(SaveSyncOutcome.BackedUp, await coordinator.BackUpAsync(record.Id));

        var target = (await coordinator.ResolveAsync(record.Id))!;
        Assert.Equal(2, _folderSync.List(target).Count);
        Assert.Equal(LocalFolderSync.ProviderKey, coordinator.LastSync(record.Id)!.Provider);

        // Its own newest snapshot isn't restored over it on the next launch
        Assert.Equal(SaveSyncOutcome.UpToDate, await coordinator.RestoreAsync(record.Id));
    }

    [Fact]
    public async Task ANewerSaveFromAnotherComputerIsRestoredBeforeLaunch()
    {
        var record = await GameAsync();
        var coordinator = Coordinator();
        await coordinator.BackUpAsync(record.Id);

        await OtherComputerSavesAsync(record, "level 9", DateTime.UtcNow.AddMinutes(5));

        Assert.Equal(SaveSyncOutcome.Restored, await coordinator.RestoreAsync(record.Id));
        Assert.Equal("level 9", File.ReadAllText(SaveFile));
        Assert.False(Directory.Exists(Path.Combine(_folder, "Conflicts")));

        Assert.Equal(SaveSyncOutcome.UpToDate, await coordinator.RestoreAsync(record.Id));
        Assert.Equal(SaveSyncOutcome.UpToDate, await coordinator.BackUpAsync(record.Id));
    }

    [Fact]
    public async Task AnUnsyncedOlderSaveHereIsKeptAsAConflictBeforeTheNewerOneIsRestored()
    {
        var record = await GameAsync();
        var coordinator = Coordinator();
        await coordinator.BackUpAsync(record.Id);

        // Played here without a backup (say the folder was offline), an hour before the other computer's save
        File.WriteAllText(SaveFile, "level 3 (here)");
        File.SetLastWriteTimeUtc(SaveFile, DateTime.UtcNow.AddHours(-1));
        await OtherComputerSavesAsync(record, "level 7 (there)", DateTime.UtcNow);

        Assert.Equal(SaveSyncOutcome.RestoredWithConflict, await coordinator.RestoreAsync(record.Id));
        Assert.Equal("level 7 (there)", File.ReadAllText(SaveFile));

        var conflict = Assert.Single(Directory.GetFiles(Path.Combine(_folder, "Conflicts"), "*.zip", SearchOption.AllDirectories));
        Assert.Equal(1, SaveArchiveService.Describe(conflict)!.FileCount);
    }

    [Fact]
    public async Task AnUnsyncedSaveHereThatsNewerWins()
    {
        var record = await GameAsync();
        var coordinator = Coordinator();
        await coordinator.BackUpAsync(record.Id);

        // Newer than the last sync, older than what was played here since
        await OtherComputerSavesAsync(record, "level 4 (there)", DateTime.UtcNow.AddMinutes(1));
        File.WriteAllText(SaveFile, "level 5 (here)");
        File.SetLastWriteTimeUtc(SaveFile, DateTime.UtcNow.AddMinutes(10));

        Assert.Equal(SaveSyncOutcome.KeptLocal, await coordinator.RestoreAsync(record.Id));
        Assert.Equal("level 5 (here)", File.ReadAllText(SaveFile));
    }

    [Fact]
    public async Task ServerGamesAndGamesTurnedOffAreLeftToTheSdk()
    {
        var local = await GameAsync();
        var coordinator = Coordinator();

        await _records.SetSaveSyncPolicyAsync(local.Id, new SaveSyncPolicy { Disabled = true });
        Assert.Equal(SaveSyncOutcome.Skipped, await coordinator.BackUpAsync(local.Id));

        await _records.SetSaveSyncPolicyAsync(local.Id, null);
        local = (await _records.GetAsync(local.Id))!;
        Assert.Equal([LocalFolderSync.ProviderKey], coordinator.PolicyFor(local, serverGame: false));
        Assert.Empty(coordinator.PolicyFor(local, serverGame: true));
        local.SaveSyncPolicy = new SaveSyncPolicy { Providers = ["lapis-server", "local-folder"] };
        Assert.Equal(["lapis-server", "local-folder"], coordinator.PolicyFor(local, serverGame: true));
    }

    [Fact]
    public async Task AProviderThatFailsDoesntStopTheOthers()
    {
        var record = await GameAsync();
        await _records.SetSaveSyncPolicyAsync(record.Id, new SaveSyncPolicy { Providers = ["broken", LocalFolderSync.ProviderKey] });
        var coordinator = Coordinator(new BrokenProvider(), _folderSync);

        Assert.Equal(SaveSyncOutcome.BackedUp, await coordinator.BackUpAsync(record.Id));
        Assert.Equal(SaveSyncOutcome.UpToDate, await coordinator.RestoreAsync(record.Id));
    }

    [Fact]
    public async Task WithoutAnInstallOrManifestThereIsNothingToSync()
    {
        var record = await GameAsync();
        File.Delete(ManifestHelper.GetPath(Install, record.Id));

        Assert.Null(await Coordinator().ResolveAsync(record.Id));
        Assert.Equal(SaveSyncOutcome.Skipped, await Coordinator().BackUpAsync(record.Id));
        Assert.Equal(SaveSyncOutcome.Skipped, await Coordinator().BackUpAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ARecordsSavePathsReachTheLaunchManifest()
    {
        await using var context = await _contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var resolved = await RecordReconciler.ResolveAsync(context, new BindingKey(SourceProviders.Local, "device", "paths"), "Paths", null, null, now);
        RecordReconciler.ReplaceSource(context, resolved.Record.SavePaths, new List<GameSavePath>
        {
            new() { Path = "{installDir}/save", Platforms = "Windows, Linux" },
            new() { Path = "HKEY_CURRENT_USER/Software/Game", Type = GamePathType.Registry },
        }, PathSources.LapisPacker);
        await RecordReconciler.SaveAsync(context, resolved, now);
        var record = (await _records.GetAsync(resolved.Record.Id))!;

        var paths = LocalGameManifest.RecordSavePaths(record);

        var file = paths.Single(p => p.Type == SavePathType.File);
        Assert.Equal("{InstallDir}/save", file.Path);
        Assert.Equal(RuntimePlatform.Windows | RuntimePlatform.Linux, file.Platforms);
        Assert.Equal(@"HKEY_CURRENT_USER\Software\Game", paths.Single(p => p.Type == SavePathType.Registry).Path);
        Assert.Equal(file.Id, LocalGameManifest.RecordSavePaths(record).Single(p => p.Type == SavePathType.File).Id);
    }

    private sealed class FakeSettings : ISettingsProvider
    {
        public Lapis.SDK.Models.Settings CurrentValue { get; } = new();

        public void Update(System.Action<Lapis.SDK.Models.Settings> patch) => patch(CurrentValue);
    }

    private sealed class BrokenProvider : ISaveSyncProvider
    {
        public string Key => "broken";
        public string DisplayName => "Broken";
        public bool IsAvailable(SaveSyncTarget target) => true;
        public Task<SaveSnapshot?> GetLatestAsync(SaveSyncTarget target, CancellationToken cancellationToken) => throw new IOException("offline");
        public Task<bool> DownloadAsync(SaveSyncTarget target, SaveSnapshot snapshot, string destination, CancellationToken cancellationToken) => throw new IOException("offline");
        public Task<SaveSnapshot?> UploadAsync(SaveSyncTarget target, string archive, DateTime savedOn, CancellationToken cancellationToken) => throw new IOException("offline");
    }
}
