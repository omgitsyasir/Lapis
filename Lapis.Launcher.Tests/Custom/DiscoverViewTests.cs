using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Discover;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>Discover's and Sources' views build and bind with their view models (no network: Steam answers 503).</summary>
public sealed class DiscoverViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-discover-" + Guid.NewGuid().ToString("N"));

    public DiscoverViewTests()
    {
        Directory.CreateDirectory(_folder);
        SteamImage.Streams = false;
    }

    public void Dispose()
    {
        SteamImage.Streams = true;
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Unavailable : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static Window Show(Control content)
    {
        var window = new Window { Content = content, Width = 1200, Height = 800 };
        window.Show();
        return window;
    }

    [AvaloniaFact]
    public async Task Discover_says_when_steam_cant_be_reached()
    {
        var handler = new Unavailable();
        var services = new ServiceCollection().BuildServiceProvider();
        var model = new DiscoverViewModel(services, new SteamStore(new Factory(handler)), new DiscoverLibrary(services));

        var window = Show(new DiscoverView { DataContext = model });
        await model.LoadAsync(force: true);

        Assert.True(model.HasMessage);
        Assert.Empty(model.Shelves);
        Assert.True(handler.Calls > 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_store_page_offers_steam_and_the_players_tools_and_keeps_the_choice()
    {
        var store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        var tools = new ExternalToolStore(store);
        var tool = tools.Save(new ExternalTool { Name = "My Installer", Command = "installer" });

        var services = new ServiceCollection().AddSingleton(tools).AddSingleton(store).BuildServiceProvider();
        var steam = new SteamStore(new Factory(new Unavailable()));
        var model = new DiscoverDetailViewModel(services, steam, new DiscoverLibrary(services), new DiscoverItem(620, "Portal 2"));

        var view = new DiscoverDetailView { DataContext = model };
        var window = Show(view);
        await model.LoadAsync();

        Assert.Equal("Steam didn't return this game's details.", model.StatusMessage);
        Assert.Equal(["Steam", "My Installer"], model.Sources.Select(s => s.Label));
        Assert.Equal("Install with Steam", model.SourceLabel);

        // The Source button runs the chosen source; its menu lists every source
        var button = view.FindControl<SplitButton>("SourceButton")!;
        Assert.Same(model.GetCommand, button.Command);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Assert.Equal(2, menu.Items.Count);

        var pick = menu.Items.OfType<MenuItem>().Last();
        pick.Command!.Execute(pick.CommandParameter);
        Assert.Equal("Get with My Installer", model.SourceLabel);
        Assert.Equal(tool.Id.ToString("N"), store.Get(DiscoverDetailViewModel.SourceKey));

        // The next page starts with it
        var next = new DiscoverDetailViewModel(services, steam, new DiscoverLibrary(services), new DiscoverItem(440, "Other"));
        Assert.Equal(tool.Id, next.SelectedSource.Tool?.Id);

        // No logo loaded: the title stands in
        Assert.True(view.FindControl<TextBlock>("TitleText")!.IsVisible);
        Assert.False(view.FindControl<Border>("OverlayCard")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_overlay_card_shows_checks_and_the_drm_notice()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var model = new DiscoverDetailViewModel(services, new SteamStore(new Factory(new Unavailable())), new DiscoverLibrary(services), new DiscoverItem(9, "Locked"));
        var view = new DiscoverDetailView { DataContext = model };
        var window = Show(view);

        model.Apply(new DiscoverAppDetails(9, "Locked", "Short", "Long", null, [], "Min", null, ["Dev"], [], ["Action"], "2011",
            [OverlayCompatibility.SteamAchievements, OverlayCompatibility.FullController], "Denuvo Anti-tamper", null));

        Assert.True(view.FindControl<Border>("OverlayCard")!.IsVisible);
        Assert.Equal([true, false, true, false], model.Features.Select(f => f.Supported));
        Assert.Equal("Lapis Achievements", model.Features[0].Label);
        Assert.False(model.IsOverlayReady);
        Assert.Equal("CHECK FIRST", model.OverlayStatus);
        Assert.Equal("Third-party DRM: Denuvo Anti-tamper", Assert.Single(model.CompatibilityNotices));
        Assert.True(model.HasRequirements);
        Assert.Equal("Dev", model.Developers);
        window.Close();
    }

    [AvaloniaFact]
    public void The_sources_card_saves_a_tool_and_refuses_an_incomplete_one()
    {
        var tools = new ExternalToolStore(new LapisStore(Path.Combine(_folder, "lapis.db")));
        var model = new SourcesSettingsViewModel(tools);
        var window = Show(new SourcesSettingsView { DataContext = model });

        model.AddCommand.Execute(null);
        model.EditName = "Fetcher";
        Assert.False(model.TrySave());
        Assert.NotNull(model.EditError);

        model.EditCommand = "fetch";
        model.EditArguments = "--app {appId}";
        Assert.True(model.TrySave());
        Assert.False(model.IsEditing);
        Assert.Equal("Fetcher", Assert.Single(model.Tools).Name);
        window.Close();
    }

    [AvaloniaFact]
    public void The_downloads_runs_panel_shows_runs()
    {
        var runner = new ExternalToolRunner(new LocalLibrarySettings(new LapisStore(Path.Combine(_folder, "lapis.db")))) { Dispatch = a => a() };
        var model = new ExternalToolRunsViewModel(runner);
        var view = new ExternalToolRunsView { DataContext = model };
        var window = Show(view);

        Assert.False(model.HasRuns);

        runner.Start(new ExternalTool { Name = "Missing", Command = "lapis-no-such-program-" + Guid.NewGuid().ToString("N") }, new ExternalToolContext(1, "X", _folder));

        Assert.True(model.HasRuns);
        Assert.True(view.IsVisible);

        model.ClearFinishedCommand.Execute(null);
        Assert.False(model.HasRuns);
        window.Close();
    }
}
