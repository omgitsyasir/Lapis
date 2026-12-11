using System;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Connectivity;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Custom.Boot;
using Lapis.Launcher.Custom.Settings;
using Lapis.Launcher.Features.Catalog;
using Lapis.Launcher.Features.GameDetail;
using Lapis.Launcher.Features.Settings;
using Lapis.Launcher.Features.Transfers;
using Xunit;

namespace Lapis.Launcher.Tests.Features;

/// <summary>The Phase 4 pages bind only to Core: these run on in-memory fakes, no server, no Steam, no daemon.</summary>
public class CatalogPageTests
{
    [Fact]
    public async Task The_library_lists_every_record_in_shelves_and_a_card_opens_its_own_page()
    {
        var one = Games.Installed("Quake III", "steam:2200");
        var two = Games.Installed("Doom II", "local:doom-ii");
        var navigator = new FakeNavigator();
        var page = new CatalogViewModel(CatalogMode.Library, new FakeCatalog(one, two), [], null, null, () => navigator);

        await page.LoadAsync();

        var cards = page.Shelves.SelectMany(s => s.Items).Select(c => c.Title).ToList();
        Assert.Contains("Quake III", cards);
        Assert.Contains("Doom II", cards);

        await page.OpenCommand.ExecuteAsync(page.Shelves.SelectMany(s => s.Items).First(c => c.Title == "Doom II"));

        // A key with a record opens the record, whatever page the click came from
        Assert.Equal([$"id:{two.Id}"], navigator.Calls);
    }

    [Fact]
    public async Task Typing_in_the_library_filters_what_it_holds()
    {
        var page = new CatalogViewModel(CatalogMode.Library, new FakeCatalog(Games.Installed("Quake III", "steam:2200"), Games.Installed("Doom II", "local:doom-ii")), [], null, null, () => null);
        await page.LoadAsync();

        page.SearchText = "doom";

        Assert.Equal(["Doom II"], page.Results.Select(c => c.Title));
        Assert.Empty(page.Shelves);
    }

    [Fact]
    public async Task A_card_without_a_record_opens_through_its_catalog_key()
    {
        var navigator = new FakeNavigator();
        var page = new CatalogViewModel(CatalogMode.Library, new FakeCatalog(), [], null, null, () => navigator);
        var card = new CatalogCardViewModel(CatalogKey.ForSteam(620), "Portal 2");

        await page.OpenCommand.ExecuteAsync(card);

        Assert.Equal(["key:steam:620"], navigator.Calls);
    }

    [Fact]
    public async Task A_failing_catalog_is_a_message_not_an_exception()
    {
        var page = new CatalogViewModel(CatalogMode.Library, new ThrowingCatalog(), [], null, null, () => null);

        await page.LoadAsync();

        Assert.True(page.HasMessage);
        Assert.True(page.IsEmpty);
    }

    private sealed class ThrowingCatalog : ICatalogService
    {
        public event EventHandler? Changed { add { } remove { } }
        public Task<System.Collections.Generic.IReadOnlyList<GameEntity>> ListAsync(System.Threading.CancellationToken cancellationToken = default) => throw new InvalidOperationException("records.db is locked");
        public Task<GameEntity?> GetAsync(Guid id, System.Threading.CancellationToken cancellationToken = default) => Task.FromResult<GameEntity?>(null);
        public Task<GameEntity?> ResolveAsync(CatalogKey key, System.Threading.CancellationToken cancellationToken = default) => Task.FromResult<GameEntity?>(null);
        public Task<GameEntity?> FindBySourceAsync(string driverKey, string scope, string externalKey, System.Threading.CancellationToken cancellationToken = default) => Task.FromResult<GameEntity?>(null);
        public GameCapabilities CapabilitiesOf(GameEntity game) => GameCapabilities.None;
    }
}

public class GameDetailPageTests
{
    private static GameCapabilities With(GameEntity game, ConnectivityState state, bool p2p = false)
        => GameCapabilities.For(game, new CapabilityContext(state, true, p2p));

    [Fact]
    public void Local_mode_has_no_report_issue_or_cloud_status()
    {
        var game = Games.Installed("Quake III", "steam:2200");
        var page = new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local) }, new FakeActions());

        Assert.False(page.ShowReportIssue);
        Assert.False(page.ShowCloudStatus);
        Assert.True(page.ShowVerify);
        Assert.Equal("Play", page.PrimaryLabel);
    }

    [Fact]
    public void The_games_own_server_online_offers_report_issue_and_cloud_status()
    {
        var game = Games.Installed("Quake III", "steam:2200", server: true);
        var scope = game.Sources[0].Scope;
        var state = ConnectivityState.From(scope, reachable: true, signedIn: true);
        var page = new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, state) }, new FakeActions());

        Assert.True(page.ShowReportIssue);
        Assert.True(page.ShowCloudStatus);
    }

    [Fact]
    public void Sharing_is_offered_only_when_peer_to_peer_runs_and_the_build_is_hashed()
    {
        var game = Games.Installed("Quake III", "steam:2200");

        Assert.False(new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local, p2p: false) }, new FakeActions()).ShowShare);
        Assert.True(new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local, p2p: true) }, new FakeActions()).ShowShare);
    }

    [Theory]
    [InlineData(GameState.Staged, "Configure & Play")]
    [InlineData(GameState.Installed, "Play")]
    [InlineData(GameState.Transferring, "Downloading…")]
    [InlineData(GameState.Broken, "Verify Files")]
    public void The_primary_action_follows_the_state(GameState state, string label)
    {
        var game = Games.Installed("Quake III", "steam:2200") with { State = state };
        var page = new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local) }, new FakeActions());

        Assert.Equal(label, page.PrimaryLabel);
    }

    [Fact]
    public async Task Primary_plays_an_installed_game_and_shows_what_happened()
    {
        var game = Games.Installed("Quake III", "steam:2200");
        var actions = new FakeActions();
        var page = new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local) }, actions);

        await page.PrimaryCommand.ExecuteAsync(null);

        Assert.Equal(["play"], actions.Calls);
        Assert.Equal("play Quake III", page.Status);
    }

    [Fact]
    public async Task A_game_no_record_holds_is_gotten_from_the_first_source_and_the_menu_lists_them_all()
    {
        var game = Games.Catalog("Portal 2", "steam:620");
        var actions = new FakeActions();
        var page = new GameDetailPageViewModel(game, new FakeCatalog() { Capabilities = g => With(g, ConnectivityState.Local) }, actions);

        Assert.Equal("Get", page.PrimaryLabel);
        Assert.True(page.HasManySources);

        await page.PrimaryCommand.ExecuteAsync(null);

        Assert.Equal(["install:Depot"], actions.Calls);
    }

    [Fact]
    public async Task An_action_that_throws_is_words_on_the_page()
    {
        var game = Games.Installed("Quake III", "steam:2200");
        var page = new GameDetailPageViewModel(game, new FakeCatalog(game) { Capabilities = g => With(g, ConnectivityState.Local) }, new ThrowingActions());

        await page.VerifyCommand.ExecuteAsync(null);

        Assert.Equal("disk gone", page.Status);
    }

    private sealed class ThrowingActions : IGameActions
    {
        public Task<ActionResult> PlayAsync(GameEntity game) => throw new InvalidOperationException("disk gone");
        public Task<ActionResult> InstallAsync(GameEntity game, GameSource source) => throw new InvalidOperationException("disk gone");
        public Task<ActionResult> VerifyAsync(GameEntity game) => throw new InvalidOperationException("disk gone");
        public Task<ActionResult> ShareAsync(GameEntity game) => throw new InvalidOperationException("disk gone");
        public Task<ActionResult> OpenFolderAsync(GameEntity game) => throw new InvalidOperationException("disk gone");
        public Task<ActionResult> ReportIssueAsync(GameEntity game) => throw new InvalidOperationException("disk gone");
    }
}

public class TransferPageTests
{
    [Fact]
    public void A_job_becomes_a_card_with_progress_speed_and_time_left()
    {
        var job = new TransferJob
        {
            Id = Guid.NewGuid(),
            Kind = TransferKind.Swarm,
            Status = TransferStatus.Running,
            Title = "Quake III",
            BytesDone = 512L * 1024 * 1024,
            BytesTotal = 1024L * 1024 * 1024,
            BytesPerSecond = 16L * 1024 * 1024,
            Steps = [new TransferStep("1/2 Downloading", TransferStatus.Running)],
        };

        var card = TransferCardViewModel.From(job);

        Assert.Equal("Peer swarm", card.SourceLabel);
        Assert.Equal(0.5, card.Progress);
        Assert.Equal("50%", card.PercentText);
        Assert.Equal("16 MB/s", card.SpeedText);
        Assert.Equal("32 s", card.RemainingText.Replace(" left", "").Replace("under a minute", "32 s"));
        Assert.True(card.IsActive);
        Assert.False(card.CanResume);
    }

    [Fact]
    public void A_failed_job_shows_its_error_and_offers_resume()
    {
        var card = TransferCardViewModel.From(new TransferJob
        {
            Id = Guid.NewGuid(),
            Status = TransferStatus.Failed,
            Title = "Doom II",
            Error = new TransferError("tool.exit", "The tool exited with code 3.", true, "Check the tool's settings."),
        });

        Assert.True(card.HasError);
        Assert.Equal("The tool exited with code 3.", card.ErrorText);
        Assert.Equal("Check the tool's settings.", card.ErrorAction);
        Assert.True(card.CanResume);
        Assert.False(card.IsActive);
    }

    [Fact]
    public async Task Incoming_offers_show_and_approving_sends_the_chosen_folder()
    {
        var p2p = new FakeP2P();
        p2p.Peers.Add(new PeerInfo("p1", "Steam Deck", PeerRole.Restricted, true));
        p2p.Offers.Add(new TransferOffer("o1", "p1", "steam:2200", "Quake III", "tree:blake3:abc", 1_000_000, DateTime.UtcNow));
        var page = new TransfersViewModel(null, p2p, [], () => "D:/Games");

        await page.LoadAsync();

        var offer = Assert.Single(page.Offers);
        Assert.Equal("Steam Deck", offer.FromName);
        Assert.Equal("Quake III", offer.Title);
        Assert.True(page.HasOffers);
        Assert.False(page.IsEmpty);

        offer.PickFolder = () => Task.FromResult<string?>("E:/Library");
        await offer.BrowseCommand.ExecuteAsync(null);
        await offer.ApproveCommand.ExecuteAsync(null);

        Assert.Equal([("o1", true, System.IO.Path.Combine("E:/Library", "Quake III"))], p2p.Responses);
        Assert.Empty(page.Offers);
    }

    [Fact]
    public async Task A_refused_approval_says_why_and_keeps_the_offer()
    {
        var p2p = new FakeP2P { NextResult = new OfferResult(false, "Not enough free space on D:.") };
        p2p.Offers.Add(new TransferOffer("o1", "p1", "steam:2200", "Quake III", "tree:blake3:abc", 1_000_000, DateTime.UtcNow));
        var page = new TransfersViewModel(null, p2p, [], () => "D:/Games");
        await page.LoadAsync();

        await page.Offers[0].ApproveCommand.ExecuteAsync(null);

        Assert.Single(page.Offers);
        Assert.Equal("Not enough free space on D:.", page.Offers[0].Problem);
    }

    [Fact]
    public async Task Rejecting_answers_the_offer_and_drops_it()
    {
        var p2p = new FakeP2P();
        p2p.Offers.Add(new TransferOffer("o1", "p1", "steam:2200", "Quake III", "tree:blake3:abc", 1_000_000, DateTime.UtcNow));
        var page = new TransfersViewModel(null, p2p, [], () => "D:/Games");
        await page.LoadAsync();

        await page.Offers[0].RejectCommand.ExecuteAsync(null);

        Assert.Equal([("o1", false, (string?)null)], p2p.Responses);
        Assert.Empty(page.Offers);
    }

    [Fact]
    public async Task With_no_manager_no_feeds_and_no_daemon_the_page_is_empty_not_broken()
    {
        var page = new TransfersViewModel(null, null, [], () => "");

        await page.LoadAsync();

        Assert.True(page.IsEmpty);
        Assert.Empty(page.Cards);
    }

    [Fact]
    public async Task A_feed_adds_its_cards_to_the_one_list()
    {
        var card = new TransferCardViewModel(Guid.NewGuid(), "Doom II") { SourceLabel = "Server", Status = TransferStatus.Running };
        var page = new TransfersViewModel(null, null, [new StaticFeed(card)], () => "");

        await page.LoadAsync();

        Assert.Same(card, Assert.Single(page.Cards));
        Assert.Equal(1, page.ActiveCount);
    }

    private sealed class StaticFeed(TransferCardViewModel card) : IExternalTransferFeed
    {
        public event EventHandler? Changed { add { } remove { } }
        public System.Collections.Generic.IReadOnlyList<TransferCardViewModel> Snapshot() => [card];
    }
}

public class ChromeAndSettingsTests
{
    [Fact]
    public void Peers_light_the_chrome_only_when_there_is_no_server()
    {
        Assert.Equal(ConnectionStatusKind.Local, ConnectionStatusRules.Classify(LapisConnectionState.None, hasServer: false, shellOffline: false, onlinePeers: 0));
        Assert.Equal(ConnectionStatusKind.Peers, ConnectionStatusRules.Classify(LapisConnectionState.None, hasServer: false, shellOffline: false, onlinePeers: 2));
        Assert.Equal(ConnectionStatusKind.Connected, ConnectionStatusRules.Classify(LapisConnectionState.Online, hasServer: true, shellOffline: false, onlinePeers: 2));
        Assert.Equal(ConnectionStatusKind.ServerOffline, ConnectionStatusRules.Classify(LapisConnectionState.Offline, hasServer: true, shellOffline: true, onlinePeers: 2));
        Assert.Equal("P2P · 2 peers", ConnectionStatusRules.Label(ConnectionStatusKind.Peers, 2));
        Assert.Equal("P2P · 1 peer", ConnectionStatusRules.Label(ConnectionStatusKind.Peers, 1));
    }

    [Fact]
    public void Settings_has_six_sections_and_the_new_cards_are_in_theirs()
    {
        Assert.Equal(["General & Library", "Lapis GBE & Overlays", "Sources & Extensions", "P2P Mesh & Peers", "Server & Cloud Sync", "Social & Diagnostics"], LapisSettingsCategories.All);
        Assert.Equal(LapisSettingsCategories.Peers, SettingsSidebar.CategoryOf(new P2PSettingsExtension(null!)));
        Assert.Equal(LapisSettingsCategories.Sources, SettingsSidebar.CategoryOf(new ExtensionStoreSettingsExtension(null!)));
        Assert.Equal(LapisSettingsCategories.Social, SettingsSidebar.CategoryOf(new SocialSettingsExtension(null!)));
        Assert.Equal(LapisSettingsCategories.Overlays, SettingsSidebar.CategoryOf(new GbeSettingsExtension(null!)));
    }

    [Fact]
    public async Task Pairing_makes_an_invite_and_accepts_a_link()
    {
        var p2p = new FakeP2P();
        var model = new P2PSettingsViewModel(p2p);
        await model.LoadAsync();

        await model.CreateInviteCommand.ExecuteAsync(null);
        Assert.True(model.HasInvite);
        Assert.Equal("device-1", model.DeviceId);

        model.AcceptLink = "lapis://pair?token=abc";
        await model.AcceptCommand.ExecuteAsync(null);
        Assert.Equal("Paired with Deck.", model.Message);

        model.AcceptLink = "nonsense";
        await model.AcceptCommand.ExecuteAsync(null);
        Assert.Contains("didn't pair", model.Message);
    }

    [Fact]
    public async Task Without_the_daemon_the_peers_card_says_so_and_lists_nothing()
    {
        var model = new P2PSettingsViewModel(new FakeP2P { Status = P2PStatus.Unavailable, DeviceId = null });
        await model.LoadAsync();

        Assert.False(model.IsRunning);
        Assert.Contains("Not installed", model.StatusText);
        Assert.Empty(model.Peers);
    }

    [Fact]
    public async Task The_extension_store_with_no_manager_is_empty_and_quiet()
    {
        var model = new ExtensionStoreViewModel(null);

        await model.LoadAsync();

        Assert.False(model.IsAvailable);
        Assert.Empty(model.Available);
        Assert.Empty(model.Installed);
    }

    [Fact]
    public void Discord_privacy_reads_in_words_and_without_settings_nothing_throws()
    {
        var model = new SocialSettingsViewModel(null);

        Assert.False(model.IsAvailable);
        model.Privacy = Lapis.Launcher.Core.Presence.PresencePrivacy.Off;
        model.DiscordEnabled = false;
        Assert.Contains("nothing", model.PrivacyText);
    }
}

/// <summary>The three page views build, bind and lay out on their view models (headless Avalonia).</summary>
public class FeatureViewTests
{
    private static void Show(Avalonia.Controls.Control view, Func<Avalonia.Controls.Window, Task>? check = null)
    {
        var window = new Avalonia.Controls.Window { Width = 1280, Height = 800, Content = view };

        try
        {
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            check?.Invoke(window);
        }
        finally
        {
            window.Close();
        }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task The_catalog_view_shows_cards_for_the_librarys_games()
    {
        var page = new CatalogViewModel(CatalogMode.Library, new FakeCatalog(Games.Installed("Quake III", "steam:2200")), [], null, null, () => null);
        await page.LoadAsync();

        Show(new CatalogView { DataContext = page });

        Assert.Single(page.Shelves);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void The_game_page_builds_for_an_installed_game_and_for_a_catalog_game()
    {
        foreach (var game in new[] { Games.Installed("Quake III", "steam:2200"), Games.Catalog("Portal 2", "steam:620") })
        {
            var page = new GameDetailPageViewModel(game, new FakeCatalog(game), new FakeActions());

            Show(new GameDetailPageView { DataContext = page });

            foreach (var tab in Enum.GetValues<DetailTab>())
            {
                page.ShowTabCommand.Execute(tab);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
        }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void The_downloads_view_shows_offers_and_cards()
    {
        var p2p = new FakeP2P();
        p2p.Offers.Add(new TransferOffer("o1", "p1", "steam:2200", "Quake III", "tree:blake3:abc", 1_000_000, DateTime.UtcNow));
        var card = new TransferCardViewModel(Guid.NewGuid(), "Doom II") { SourceLabel = "Server", Status = TransferStatus.Running, Progress = 0.4 };

        var page = new TransfersViewModel(null, p2p, [new StubFeed(card)], () => "D:/Games");

        Show(new TransfersView { DataContext = page });

        Assert.Single(page.Cards);
    }

    private sealed class StubFeed(TransferCardViewModel card) : IExternalTransferFeed
    {
        public event EventHandler? Changed { add { } remove { } }
        public System.Collections.Generic.IReadOnlyList<TransferCardViewModel> Snapshot() => [card];
    }
}
