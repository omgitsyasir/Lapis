using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Abstractions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// The zero-gate boot's UI pieces: the library's view of record-only games, and Settings → Servers.
/// </summary>
public sealed class ZeroGateUiTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-zerogate-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;
    private readonly GameRecordStore _records;
    private readonly ServerProfileStore _profiles;
    private readonly ServerProfileService _profileService;

    public ZeroGateUiTests()
    {
        Directory.CreateDirectory(_folder);
        _services = new ServiceCollection().AddLapisRecords(Path.Combine(_folder, "records.db")).BuildServiceProvider();
        _records = _services.GetRequiredService<GameRecordStore>();
        _records.MigrateAsync().GetAwaiter().GetResult();

        var store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _profiles = new ServerProfileStore(store, new SecretProtector(Path.Combine(_folder, "Keys", "key"), useDpapi: false));
        _profileService = new ServerProfileService(_profiles, new FakeSettings(), new ServiceCollection().BuildServiceProvider());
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

    private async Task<GameRecord> RecordAsync(string title, BindingKey binding, string? folder)
    {
        var contexts = _services.GetRequiredService<IDbContextFactory<LapisRecordsContext>>();
        await using var context = await contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var resolved = await RecordReconciler.ResolveAsync(context, binding, title, null, null, now);

        if (folder != null)
            RecordReconciler.ApplyBaseLayer(context, resolved.Record, folder, null, null, now);

        await RecordReconciler.SaveAsync(context, resolved, now);
        return (await _records.GetAsync(resolved.Record.Id))!;
    }

    private static BindingKey LocalKey() => new(SourceProviders.Local, "device", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task The_library_lists_record_only_games_but_not_server_games_or_ones_already_shown()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Games", "Local Game")).FullName;
        var local = await RecordAsync("Local Game", LocalKey(), folder);
        var gone = await RecordAsync("Gone Game", LocalKey(), Path.Combine(_folder, "Games", "Missing"));
        var shown = await RecordAsync("Shown Game", LocalKey(), null);
        await RecordAsync("Server Game", new BindingKey(SourceProviders.LapisServer, "server.lan", Guid.NewGuid().ToString()), folder + "-server");

        var items = await RecordLibrary.ItemsAsync(_services, [shown.Id]);

        Assert.Equal(["Gone Game", "Local Game"], items.Select(i => i.Title).OrderBy(t => t));
        Assert.True(items.Single(i => i.Id == local.Id).IsInstalled);
        Assert.False(items.Single(i => i.Id == gone.Id).IsInstalled);
    }

    [Fact]
    public async Task A_record_only_game_opens_with_its_folder_and_a_server_game_is_left_to_upstream()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Games", "Mine")).FullName;
        var local = await RecordAsync("Mine", LocalKey(), folder);
        var server = await RecordAsync("Theirs", new BindingKey(SourceProviders.LapisServer, "server.lan", Guid.NewGuid().ToString()), null);

        var details = await RecordLibrary.DetailsAsync(_services, local.Id);
        Assert.Equal("Mine", details!.Title);
        Assert.True(RecordLibrary.IsRecordOnly(details));
        Assert.False(RecordLibrary.IsRecordOnly(new Lapis.SDK.Models.Game { Id = local.Id }));
        Assert.Null(await RecordLibrary.DetailsAsync(_services, server.Id));
        Assert.Null(await RecordLibrary.DetailsAsync(_services, Guid.NewGuid()));

        (bool Installed, string? Folder)? applied = null;
        await RecordLibrary.ApplyToActionBarAsync(_services, local.Id, (i, f) => applied = (i, f));
        Assert.Equal((true, folder), applied);

        applied = null;
        await RecordLibrary.ApplyToActionBarAsync(_services, server.Id, (i, f) => applied = (i, f));
        Assert.Null(applied);
    }

    [Fact]
    public async Task Without_records_nothing_is_added()
    {
        var none = new ServiceCollection().BuildServiceProvider();

        Assert.Empty(await RecordLibrary.ItemsAsync(none, []));
        Assert.Null(await RecordLibrary.DetailsAsync(none, Guid.NewGuid()));
    }

    [Fact]
    public void Adding_a_server_checks_its_address_and_headers()
    {
        var model = new ServerSettingsViewModel(_profileService, null);
        model.AddCommand.Execute(null);

        model.EditAddress = "not a url at all://";
        Assert.False(model.TrySave());
        Assert.NotNull(model.EditError);

        model.EditAddress = "lapis.example.com";
        model.AddHeaderCommand.Execute(null);
        model.EditHeaders[0].Name = "Authorization";
        model.EditHeaders[0].Value = "x";
        Assert.False(model.TrySave());
        Assert.Contains("set by Lapis", model.EditError);

        model.EditHeaders[0].Name = "X-Pangolin-Access-Token";
        model.EditHeaders[0].Value = "s3cret";
        model.EditHeaders[0].IsSecret = true;
        model.AddHeaderCommand.Execute(null); // a blank row is ignored
        Assert.True(model.TrySave());

        var saved = Assert.Single(_profileService.Profiles);
        Assert.Equal(new Uri("http://lapis.example.com/"), saved.BaseUrl);
        Assert.Equal(new ServerProxyHeader("X-Pangolin-Access-Token", "s3cret", true), Assert.Single(saved.ProxyHeaders));
        Assert.False(model.IsEditing);
        Assert.Single(model.Servers);

        model.AddCommand.Execute(null);
        model.EditAddress = "http://LAPIS.example.com";
        Assert.False(model.TrySave());
        Assert.Contains("already has that address", model.EditError);
    }

    [Fact]
    public void Editing_keeps_a_secret_left_empty_and_never_shows_it()
    {
        _profileService.Add(new Uri("https://home.lan"), "Home", [new ServerProxyHeader("X-Token", "hidden", true), new ServerProxyHeader("X-Plain", "shown", false)]);
        var model = new ServerSettingsViewModel(_profileService, null);

        model.Servers[0].EditCommand.Execute(null);

        Assert.Equal("", model.EditHeaders[0].Value);
        Assert.Equal("shown", model.EditHeaders[1].Value);

        model.EditName = "Home Server";
        Assert.True(model.TrySave());

        var saved = Assert.Single(_profileService.Profiles);
        Assert.Equal("Home Server", saved.DisplayName);
        Assert.Equal("hidden", saved.ProxyHeaders.Single(h => h.Name == "X-Token").Value);
    }

    [Fact]
    public async Task Removing_a_server_takes_two_clicks()
    {
        _profileService.Add(new Uri("https://away.lan"), "Away");
        var model = new ServerSettingsViewModel(_profileService, null);

        await model.Servers[0].RemoveCommand.ExecuteAsync(null);
        Assert.Single(_profileService.Profiles);
        Assert.Equal("Remove?", model.Servers[0].RemoveLabel);

        await model.Servers[0].RemoveCommand.ExecuteAsync(null);
        Assert.Empty(_profileService.Profiles);
        Assert.Empty(model.Servers);
    }

    private sealed class FakeSettings : ISettingsProvider
    {
        public Lapis.SDK.Models.Settings CurrentValue { get; } = new();

        public void Update(Action<Lapis.SDK.Models.Settings> patch) => patch(CurrentValue);
    }
}
