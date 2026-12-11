using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Connectivity;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public class CatalogKeyTests
{
    [Theory]
    [InlineData("steam:220", "steam", "220")]
    [InlineData("STEAM:220", "steam", "220")]
    [InlineData("gog:1207658924", "gog", "1207658924")]
    [InlineData("local:half-life-2", "local", "half-life-2")]
    [InlineData("p2p:abc", "p2p", "abc")]
    public void Keys_parse_with_a_lowercase_namespace(string text, string ns, string key)
    {
        CatalogKey.TryParse(text, out var parsed).ShouldBeTrue();
        parsed.Namespace.ShouldBe(ns);
        parsed.Key.ShouldBe(key);
        parsed.ToString().ShouldBe($"{ns}:{key}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("steam")]
    [InlineData(":220")]
    [InlineData("steam:")]
    [InlineData("steam:22a")]
    [InlineData("gog:x")]
    [InlineData("local:has space")]
    [InlineData("we!rd:1")]
    public void Malformed_keys_are_refused(string? text)
    {
        CatalogKey.TryParse(text, out var key).ShouldBeFalse();
        key.IsEmpty.ShouldBeTrue();
        Should.Throw<FormatException>(() => CatalogKey.Parse(text ?? ""));
    }

    [Fact]
    public void Steam_keys_give_their_app_id_and_others_dont()
    {
        CatalogKey.ForSteam(620).ShouldBe(CatalogKey.Parse("steam:620"));
        CatalogKey.ForSteam(620).TryGetSteamAppId(out var appId).ShouldBeTrue();
        appId.ShouldBe(620);
        CatalogKey.ForSteam(620).IsStore.ShouldBeTrue();
        CatalogKey.Parse("local:x").TryGetSteamAppId(out _).ShouldBeFalse();
        CatalogKey.Parse("local:x").IsLocal.ShouldBeTrue();
        default(CatalogKey).ToString().ShouldBe("");
    }
}

public class ConnectivityStateTests
{
    [Fact]
    public void No_server_is_local_never_offline()
    {
        ConnectivityState.From(null, reachable: false, signedIn: false).ShouldBe(ConnectivityState.Local);
        ConnectivityState.From("", reachable: false, signedIn: false).Label.ShouldBe("Local");
        ConnectivityState.From(null, false, false, peers: 2).ShouldSatisfyAllConditions(
            s => s.Mode.ShouldBe(ConnectivityMode.Peers),
            s => s.Label.ShouldBe("P2P · 2 peers"));
        ConnectivityState.From(null, false, false, peers: 1).Label.ShouldBe("P2P · 1 peer");
    }

    [Fact]
    public void A_configured_server_is_connected_signed_out_or_offline()
    {
        var online = ConnectivityState.From("http://s", reachable: true, signedIn: true);
        online.ServerOnline.ShouldBeTrue();
        online.Label.ShouldBe("Server Connected");

        var signedOut = ConnectivityState.From("http://s", reachable: true, signedIn: false);
        signedOut.ServerOnline.ShouldBeFalse();
        signedOut.Label.ShouldBe("Signed Out");

        var offline = ConnectivityState.From("http://s", reachable: false, signedIn: true);
        offline.Mode.ShouldBe(ConnectivityMode.ServerOffline);
        offline.HasServer.ShouldBeTrue();
        offline.Label.ShouldBe("Server Offline");
    }
}

public class GameCapabilitiesTests
{
    private const string Server = "http://server";

    private static GameEntity Game(GameState state, string? folder = "C:/Games/HL2", string? server = Server, string? treeHash = null, params GameSource[] more)
        => new()
        {
            Id = Guid.NewGuid(),
            CatalogKey = CatalogKey.ForSteam(220),
            Title = "Half-Life 2",
            State = state,
            HasRecord = true,
            Install = folder == null ? null : new InstallInfo(folder, "1.0", TreeHash: treeHash),
            Sources = (server == null ? [] : new[] { new GameSource(GameSourceKind.Server, "lapis-server", server, Guid.NewGuid().ToString("D")) }).Concat(more).ToList(),
        };

    private static CapabilityContext Online => new(ConnectivityState.From(Server, true, true));

    [Fact]
    public void Without_a_server_local_actions_stay_and_server_ones_go()
    {
        var caps = GameCapabilities.For(Game(GameState.Installed), CapabilityContext.Offline);

        caps.CanPlay.ShouldBeTrue();
        caps.CanUninstall.ShouldBeTrue();
        caps.CanVerifyTreeHash.ShouldBeTrue();
        caps.CanConfigureOverlay.ShouldBeTrue();
        caps.CanSyncSaves.ShouldBeTrue(); // Save Backups
        caps.CanReportIssue.ShouldBeFalse();
        caps.HasServerTools.ShouldBeFalse();
        caps.CanManageServerLibrary.ShouldBeFalse();
        caps.ShowsServerCloudStatus.ShouldBeFalse();
        caps.CanInstall.ShouldBeFalse();
    }

    [Fact]
    public void Its_server_online_turns_server_actions_on()
    {
        var caps = GameCapabilities.For(Game(GameState.Installed), Online);

        caps.CanReportIssue.ShouldBeTrue();
        caps.HasServerTools.ShouldBeTrue();
        caps.ShowsServerCloudStatus.ShouldBeTrue();
    }

    [Fact]
    public void A_server_that_isnt_the_games_doesnt_count()
    {
        var caps = GameCapabilities.For(Game(GameState.Installed), new CapabilityContext(ConnectivityState.From("http://another", true, true)));

        caps.CanReportIssue.ShouldBeFalse();
        caps.ShowsServerCloudStatus.ShouldBeFalse();
    }

    [Fact]
    public void A_record_only_game_never_shows_server_cloud_status()
    {
        var caps = GameCapabilities.For(Game(GameState.Installed, server: null), Online);

        caps.CanPlay.ShouldBeTrue();
        caps.ShowsServerCloudStatus.ShouldBeFalse();
        caps.CanReportIssue.ShouldBeFalse();
        GameCapabilities.For(Game(GameState.Installed, server: null), Online with { LocalSaveBackups = false }).CanSyncSaves.ShouldBeFalse();
    }

    [Fact]
    public void Installing_needs_something_that_can_deliver_the_files()
    {
        GameCapabilities.For(Game(GameState.Available, folder: null), Online).CanInstall.ShouldBeTrue();
        GameCapabilities.For(Game(GameState.Available, folder: null), CapabilityContext.Offline).CanInstall.ShouldBeFalse();

        var depot = new GameSource(GameSourceKind.Depot, "external-tool", "", "620");
        GameCapabilities.For(Game(GameState.Catalog, folder: null, server: null, more: depot), CapabilityContext.Offline).CanInstall.ShouldBeTrue();
        GameCapabilities.For(Game(GameState.Catalog, folder: null), CapabilityContext.Offline).CanPlay.ShouldBeFalse();
    }

    [Fact]
    public void Staged_games_configure_but_dont_play_and_sharing_needs_a_hash_and_p2p()
    {
        var staged = GameCapabilities.For(Game(GameState.Staged), CapabilityContext.Offline);
        staged.CanPlay.ShouldBeFalse();
        staged.CanConfigureOverlay.ShouldBeTrue();

        var p2p = CapabilityContext.Offline with { P2PAvailable = true };
        GameCapabilities.For(Game(GameState.Installed), p2p).CanShareP2P.ShouldBeFalse();
        GameCapabilities.For(Game(GameState.Installed, treeHash: "tree:blake3:ab"), p2p).CanShareP2P.ShouldBeTrue();
        GameCapabilities.For(Game(GameState.Installed, treeHash: "tree:blake3:ab"), CapabilityContext.Offline).CanShareP2P.ShouldBeFalse();
    }

    [Fact]
    public void Game_states_say_which_have_files()
    {
        GameState.Installed.HasFiles().ShouldBeTrue();
        GameState.Staged.HasFiles().ShouldBeTrue();
        GameState.Available.HasFiles().ShouldBeFalse();
        GameState.Transferring.IsTransferring().ShouldBeTrue();
        GameState.Installed.IsTransferring().ShouldBeFalse();
    }
}

public class MetadataAndArtworkTests
{
    [Fact]
    public void Fill_from_only_fills_gaps()
    {
        var server = new GameMetadata { Description = "From the server", Genres = ["Shooter"], Source = "lapis-server" };
        var steam = new GameMetadata
        {
            Description = "From Steam",
            ShortDescription = "Short",
            Genres = ["Action"],
            Developers = ["Valve"],
            ReleasedOn = new DateTime(2004, 11, 16),
            Protection = new ProtectionInfo(["Steam"], []),
            Source = "steam",
        };

        var merged = server.FillFrom(steam);

        merged.Description.ShouldBe("From the server");
        merged.ShortDescription.ShouldBe("Short");
        merged.Genres.ShouldBe(["Shooter"]);
        merged.Developers.ShouldBe(["Valve"]);
        merged.ReleasedOn.ShouldBe(new DateTime(2004, 11, 16));
        merged.Protection.Drm.ShouldBe(["Steam"]);
        merged.Source.ShouldBe("lapis-server");
        GameMetadata.Empty.IsEmpty.ShouldBeTrue();
        merged.IsEmpty.ShouldBeFalse();
        merged.ShouldBe(server.FillFrom(steam));
    }

    [Theory]
    [InlineData(new[] { "Denuvo Anti-tamper" }, new string[0], null, true)]
    [InlineData(new string[0], new[] { "Easy Anti-Cheat" }, null, true)]
    [InlineData(new string[0], new[] { "EAC" }, null, true)]
    [InlineData(new string[0], new[] { "BattlEye" }, null, true)]
    [InlineData(new string[0], new string[0], "Uses Denuvo Anti-tamper", true)]
    [InlineData(new[] { "Steam" }, new string[0], null, false)]
    [InlineData(new string[0], new[] { "VAC" }, null, false)]
    public void Invasive_drm_and_kernel_anti_cheat_block_automatic_overlays(string[] drm, string[] antiCheat, string? notice, bool blocks)
    {
        var protection = new ProtectionInfo(drm, antiCheat, notice);

        protection.BlocksAutomaticOverlay.ShouldBe(blocks);
        protection.RequiresCaution.ShouldBeTrue();
        Overlays.OverlayPlan.SafetyFor(protection, Overlays.OverlaySafety.Automatic)
            .ShouldBe(blocks ? Overlays.OverlaySafety.Blocked : Overlays.OverlaySafety.AskFirst);
    }

    [Fact]
    public void Nothing_known_is_not_caution()
    {
        ProtectionInfo.None.IsKnown.ShouldBeFalse();
        ProtectionInfo.None.RequiresCaution.ShouldBeFalse();
        Overlays.OverlayPlan.SafetyFor(ProtectionInfo.None, Overlays.OverlaySafety.Automatic).ShouldBe(Overlays.OverlaySafety.Automatic);
        new ProtectionInfo([], [], RequiresThirdPartyAccount: true).IsKnown.ShouldBeTrue();
    }

    [Fact]
    public void Artwork_prefers_an_existing_local_file_then_the_url()
    {
        var file = Path.GetTempFileName();

        try
        {
            new ArtworkImage(ArtworkKind.Poster, file, "https://cdn/p.jpg").Best.ShouldBe(file);
            new ArtworkImage(ArtworkKind.Poster, file + ".gone", "https://cdn/p.jpg").Best.ShouldBe("https://cdn/p.jpg");
            new ArtworkImage(ArtworkKind.Poster, null).Best.ShouldBeNull();

            var set = new ArtworkSet { Images = [new ArtworkImage(ArtworkKind.Hero, null, "h"), new ArtworkImage(ArtworkKind.Poster, file)] };
            set.Poster!.LocalPath.ShouldBe(file);
            set.Hero!.RemoteUrl.ShouldBe("h");
            set.Logo.ShouldBeNull();
        }
        finally
        {
            File.Delete(file);
        }
    }
}
