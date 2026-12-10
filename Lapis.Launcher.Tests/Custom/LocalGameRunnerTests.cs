using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ManifestAction = Lapis.SDK.Models.Manifest.Action;
using ManifestGame = Lapis.SDK.Models.Manifest.Game;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>Record-only games: the manifest they run with, and the play sessions their runs leave in records.db.</summary>
public sealed class LocalGameRunnerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-runner-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;
    private readonly IDbContextFactory<LapisRecordsContext> _contexts;
    private readonly GameRecordStore _store;
    private readonly LapisDevice _device;

    public LocalGameRunnerTests()
    {
        Directory.CreateDirectory(_folder);
        _services = new ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")).BuildServiceProvider();
        _contexts = _services.GetRequiredService<IDbContextFactory<LapisRecordsContext>>();
        _store = _services.GetRequiredService<GameRecordStore>();
        _store.MigrateAsync().GetAwaiter().GetResult();
        _device = new LapisDevice(new LapisStore(Path.Combine(_folder, "lapis.db")));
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

    private string GameFolder(string name, params string[] files)
    {
        var folder = Path.Combine(_folder, "Games", name);
        Directory.CreateDirectory(folder);

        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.EndsWith(".json") ? "" : "x");
        }

        return folder;
    }

    private async Task<GameRecord> RecordAsync(string title, string? folder)
    {
        await using var context = await _contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var resolved = await RecordReconciler.ResolveAsync(context, new BindingKey(SourceProviders.Local, "device", Guid.NewGuid().ToString("N")), title, null, null, now);

        if (folder != null)
            RecordReconciler.ApplyBaseLayer(context, resolved.Record, folder, null, null, now);

        await RecordReconciler.SaveAsync(context, resolved, now);
        return (await _store.GetAsync(resolved.Record.Id))!;
    }

    private LocalGameRunner Runner(Func<string, Guid, ManifestAction, DateTime?, Task>? run = null)
        => new(_store, null!, _device) { RunGameOverride = run };

    [Fact]
    public async Task LapisPackersExecutablesBecomeActionsNativeFirst()
    {
        var folder = GameFolder("Packed", "bin/game.exe", "bin/game.x86_64", "tools/editor.exe");
        File.WriteAllText(Path.Combine(folder, LapisPackerManifest.FileName), """
            { "title": "Packed", "executables": [
                { "path": "bin/game.exe", "platform": "windows" },
                { "path": "bin/game.x86_64", "platform": "linux" },
                { "path": "tools/editor.exe", "platform": "windows" },
                { "path": "missing.exe", "platform": "windows" } ] }
            """);
        var record = await RecordAsync("Packed", folder);

        var (manifest, source) = LocalGameManifest.Build(record, folder, RuntimePlatform.Linux)!.Value;

        Assert.Equal(LocalManifestSource.LapisPacker, source);
        Assert.Equal(record.Id, manifest.Id);
        Assert.Equal(["game", "game", "editor"], manifest.Actions.Select(a => a.Name));
        Assert.Equal(RuntimePlatform.Linux, manifest.Actions.First().Platforms);
        Assert.Equal(ActionType.Primary, manifest.Actions.First().Type);
        Assert.All(manifest.Actions.Skip(1), a => Assert.Equal(ActionType.Secondary, a.Type));
        Assert.StartsWith("{InstallDir}", manifest.Actions.First().Path);

        var onWindows = LocalGameManifest.Build(record, folder, RuntimePlatform.Windows)!.Value.Manifest;
        Assert.Equal([RuntimePlatform.Windows, RuntimePlatform.Windows], onWindows.Actions.Select(a => a.Platforms));
    }

    [Fact]
    public async Task WithoutADescriptionTheProgramNamedLikeTheGameIsPrimary()
    {
        var folder = GameFolder("Cool Game", "Launcher.exe", "bin/CoolGame.exe", "unins000.exe");
        var record = await RecordAsync("Cool Game", folder);

        var (manifest, source) = LocalGameManifest.Build(record, folder, RuntimePlatform.Windows)!.Value;

        Assert.Equal(LocalManifestSource.Programs, source);
        Assert.Equal(["CoolGame", "Launcher"], manifest.Actions.Select(a => a.Name));
    }

    [Fact]
    public async Task AnotherLaunchersManifestLendsItsActions()
    {
        var folder = GameFolder("Installed", "game.exe");
        var other = new ManifestGame { Id = Guid.NewGuid(), Title = "Installed" };
        other.Actions.Add(new ManifestAction { Name = "Play", Path = "{InstallDir}\\game.exe", Arguments = "-windowed", Type = ActionType.Primary });
        ManifestHelper.Write(other, folder);
        var record = await RecordAsync("Installed", folder);

        var (manifest, source) = LocalGameManifest.Build(record, folder, RuntimePlatform.Windows)!.Value;

        Assert.Equal(LocalManifestSource.LauncherManifest, source);
        Assert.Equal(record.Id, manifest.Id);
        Assert.Equal("-windowed", Assert.Single(manifest.Actions).Arguments);
    }

    [Fact]
    public async Task TheManifestIsWrittenOnceThenThePlayersEditsAreKept()
    {
        var folder = GameFolder("Editable", "Editable.exe");
        var record = await RecordAsync("Editable", folder);

        var first = (await Runner().PrepareAsync(record.Id, RuntimePlatform.Windows))!;
        Assert.Equal(LocalManifestSource.Programs, first.Source);
        Assert.True(ManifestHelper.Exists(folder, record.Id));

        var edited = ManifestHelper.Read<ManifestGame>(folder, record.Id);
        edited.Actions.Single().Arguments = "-dx11";
        ManifestHelper.Write(edited, folder);

        var second = (await Runner().PrepareAsync(record.Id, RuntimePlatform.Windows))!;
        Assert.Equal(LocalManifestSource.Existing, second.Source);
        Assert.Equal("-dx11", Assert.Single(second.Actions).Arguments);
    }

    [Fact]
    public async Task WhatCantBeRunSaysWhy()
    {
        var notInstalled = await RecordAsync("Nowhere", null);
        var gone = await RecordAsync("Gone", Path.Combine(_folder, "Games", "Gone"));
        var empty = await RecordAsync("Empty", GameFolder("Empty", "readme.txt"));

        Assert.Null(await Runner().PrepareAsync(Guid.NewGuid()));
        Assert.Contains("isn't installed", (await Assert.ThrowsAsync<InvalidOperationException>(() => Runner().PrepareAsync(notInstalled.Id))).Message);
        Assert.Contains("isn't there", (await Assert.ThrowsAsync<InvalidOperationException>(() => Runner().PrepareAsync(gone.Id))).Message);
        Assert.Contains("Nothing in", (await Assert.ThrowsAsync<InvalidOperationException>(() => Runner().PrepareAsync(empty.Id))).Message);
    }

    [Fact]
    public async Task ARunIsAPlaySessionInRecordsDbEvenWhenTheGameFails()
    {
        var folder = GameFolder("Timed", "Timed.exe");
        var record = await RecordAsync("Timed", folder);
        var calls = new List<(string Folder, Guid Id, DateTime? LastRun)>();
        var runner = Runner(async (f, id, _, lastRun) => { calls.Add((f, id, lastRun)); await Task.Delay(20); });
        var launch = (await runner.PrepareAsync(record.Id, RuntimePlatform.Windows))!;

        await runner.RunAsync(launch, launch.Actions[0]);

        var session = Assert.Single(await _store.ListLocalPlaySessionsAsync(record.Id));
        Assert.NotNull(session.EndedOn);
        Assert.Equal(_device.DeviceId.ToString("D"), session.DeviceId);
        Assert.Equal((folder, record.Id, (DateTime?)null), calls.Single());

        var failing = Runner((_, _, _, _) => throw new InvalidOperationException("crashed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.RunAsync(launch, launch.Actions[0]));

        var sessions = await _store.ListLocalPlaySessionsAsync(record.Id);
        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, s => Assert.NotNull(s.EndedOn));

        await runner.RunAsync(launch, launch.Actions[0]);
        Assert.Equal(sessions.Max(s => s.EndedOn), calls.Last().LastRun);
    }

    [Theory]
    [InlineData(RuntimePlatform.None, RuntimePlatform.Windows, true)]
    [InlineData(RuntimePlatform.Windows, RuntimePlatform.Linux, true)]
    [InlineData(RuntimePlatform.Linux, RuntimePlatform.Windows, false)]
    [InlineData(RuntimePlatform.Windows, RuntimePlatform.macOS, false)]
    public void WindowsProgramsRunOnLinuxThroughARunner(RuntimePlatform program, RuntimePlatform host, bool runs)
        => Assert.Equal(runs, LocalGameManifest.RunsOn(program, host));
}
