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

    private Lapis.Launcher.Services.Catalog.LauncherGameStore Store(string server = "http://server.lan")
        => new(_services.GetRequiredService<IDbContextFactory<LapisRecordsContext>>(), _records, new Lapis.Launcher.Services.Catalog.FixedServerKeySource(server));

    [Fact]
    public async Task The_library_lists_record_only_games_with_their_folders()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Games", "Local Game")).FullName;
        var local = await RecordAsync("Local Game", LocalKey(), folder);
        var gone = await RecordAsync("Gone Game", LocalKey(), Path.Combine(_folder, "Games", "Missing"));
        await RecordAsync("Server Game", new BindingKey(SourceProviders.LapisServer, "http://server.lan", Guid.NewGuid().ToString()), null);

        var games = await Store().ListLibraryAsync();

        // A server's game it hasn't sent (no catalog entry, nothing installed) isn't listed
        Assert.Equal(["Gone Game", "Local Game"], games.Select(g => g.Title).OrderBy(t => t));

        var item = new Lapis.Launcher.Models.ListItem(games.Single(g => g.Id == local.Id));
        Assert.Equal(Lapis.Launcher.Models.ListItemState.Installed, item.State);
        Assert.Equal(Lapis.Launcher.Models.ListItemState.NotInstalled, new Lapis.Launcher.Models.ListItem(games.Single(g => g.Id == gone.Id)).State);
    }

    [Fact]
    public async Task A_record_only_game_opens_by_its_record_id_with_its_folder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Games", "Mine")).FullName;
        var local = await RecordAsync("Mine", LocalKey(), folder);
        var server = await RecordAsync("Theirs", new BindingKey(SourceProviders.LapisServer, "http://server.lan", Guid.NewGuid().ToString()), null);

        var game = (await Store().GetAsync(local.Id))!;
        Assert.Equal("Mine", game.Title);
        Assert.False(game.FromServer);
        Assert.True(game.Installed);
        Assert.Equal(folder, game.InstallDirectory);

        Assert.True(RecordLibrary.IsRecordOnly(local));
        Assert.True(RecordLibrary.IsInstalled(local));
        Assert.False(RecordLibrary.IsRecordOnly(server));
        Assert.Null(await Store().GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_library_page_id_is_the_record_for_record_only_games_and_the_server_game_otherwise()
    {
        var local = await RecordAsync("Mine", LocalKey(), null);
        var serverGame = Guid.NewGuid();
        var server = await RecordAsync("Theirs", new BindingKey(SourceProviders.LapisServer, "http://server.lan", serverGame.ToString()), null);

        Assert.Equal(local.Id, RecordLibrary.LibraryGameId(local, "http://server.lan"));
        Assert.Equal(serverGame, RecordLibrary.LibraryGameId(server, "http://server.lan"));
        // Another server active: still the game on the server that has it
        Assert.Equal(serverGame, RecordLibrary.LibraryGameId(server, "http://other"));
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
