using System;
using System.IO;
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
    public async Task A_store_page_shows_details_and_the_players_tools()
    {
        var store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        var tools = new ExternalToolStore(store);
        tools.Save(new ExternalTool { Name = "My Installer", Command = "installer" });

        var services = new ServiceCollection().AddSingleton(tools).BuildServiceProvider();
        var steam = new SteamStore(new Factory(new Unavailable()));
        var model = new DiscoverDetailViewModel(services, steam, new DiscoverLibrary(services), new DiscoverItem(620, "Portal 2", "$9.99", 0, null));

        var window = Show(new DiscoverDetailView { DataContext = model });
        await model.LoadAsync();

        Assert.Equal("Steam didn't return this game's details.", model.StatusMessage);
        Assert.Equal("My Installer", Assert.Single(model.Tools).Label);

        model.Apply(new DiscoverAppDetails(620, "Portal 2", "Short", "Long", null, null, [], "Min", null, ["Valve"], [], ["Action"], "2011", "$9.99", false));
        Assert.True(model.HasRequirements);
        Assert.Contains("Developer: Valve", model.Facts);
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
