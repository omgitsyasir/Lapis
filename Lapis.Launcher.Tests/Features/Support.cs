using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Connectivity;
using Lapis.Launcher.Core.Discover;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Features;
using Lapis.Launcher.Features.GameDetail;

namespace Lapis.Launcher.Tests.Features;

internal sealed class FakeCatalog(params GameEntity[] games) : ICatalogService
{
    public List<GameEntity> Games { get; } = games.ToList();


    public Func<GameEntity, GameCapabilities> Capabilities { get; set; } = g => GameCapabilities.For(g, CapabilityContext.Offline);

    public event EventHandler? Changed;

    public Task<IReadOnlyList<GameEntity>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GameEntity>>(Games.ToList());

    public Task<GameEntity?> GetAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Games.FirstOrDefault(g => g.Id == id));

    public Task<GameEntity?> ResolveAsync(CatalogKey key, CancellationToken cancellationToken = default) => Task.FromResult(Games.FirstOrDefault(g => g.CatalogKey == key));

    public Task<GameEntity?> FindBySourceAsync(string driverKey, string scope, string externalKey, CancellationToken cancellationToken = default) => Task.FromResult<GameEntity?>(null);

    public GameCapabilities CapabilitiesOf(GameEntity game) => Capabilities(game);

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeActions : IGameActions
{
    public List<string> Calls { get; } = [];

    public Task<ActionResult> PlayAsync(GameEntity game) => Record("play", game);

    public Task<ActionResult> InstallAsync(GameEntity game, GameSource source) => Record("install:" + source.Kind, game);

    public Task<ActionResult> VerifyAsync(GameEntity game) => Record("verify", game);

    public Task<ActionResult> ShareAsync(GameEntity game) => Record("share", game);

    public Task<ActionResult> OpenFolderAsync(GameEntity game) => Record("folder", game);

    public Task<ActionResult> ReportIssueAsync(GameEntity game) => Record("report", game);

    private Task<ActionResult> Record(string what, GameEntity game)
    {
        Calls.Add(what);
        return Task.FromResult(new ActionResult(true, what + " " + game.Title));
    }
}

internal sealed class FakeNavigator : IFeatureNavigator
{
    public List<string> Calls { get; } = [];

    public Task OpenGameAsync(CatalogKey key, string? title = null, string? posterUrl = null)
    {
        Calls.Add("key:" + key);
        return Task.CompletedTask;
    }

    public Task OpenGameAsync(Guid id)
    {
        Calls.Add("id:" + id);
        return Task.CompletedTask;
    }

    public void OpenLibrary() => Calls.Add("library");
    public void OpenDiscover() => Calls.Add("discover");
    public void OpenDepot() => Calls.Add("depot");
    public void OpenPeers() => Calls.Add("peers");
    public void OpenDownloads() => Calls.Add("downloads");
    public void OpenSettings(string? section = null) => Calls.Add("settings:" + section);
}

internal sealed class FakeP2P : IP2PService
{
    public P2PStatus Status { get; set; } = P2PStatus.Running;
    public string? DeviceId { get; set; } = "device-1";
    public List<PeerInfo> Peers { get; } = [];
    public List<TransferOffer> Offers { get; } = [];
    public List<(string Id, bool Accept, string? Destination)> Responses { get; } = [];
    public OfferResult NextResult { get; set; } = OfferResult.Success;
    public string? NextLink { get; set; } = "lapis://pair?x=1";

    public event EventHandler? StatusChanged { add { } remove { } }
    public event EventHandler? PeersChanged { add { } remove { } }
    public event EventHandler? OffersChanged { add { } remove { } }

    public Task<IReadOnlyList<PeerInfo>> ListPeersAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PeerInfo>>(Peers.ToList());
    public Task<string?> CreatePairingLinkAsync(PeerRole role, CancellationToken cancellationToken = default) => Task.FromResult(NextLink);
    public Task<PeerInfo?> AcceptPairingAsync(string link, CancellationToken cancellationToken = default)
        => Task.FromResult<PeerInfo?>(link.StartsWith("lapis://pair") ? new PeerInfo("p2", "Deck", PeerRole.Restricted, true) : null);
    public Task<bool> SetRoleAsync(string peerId, PeerRole role, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<IReadOnlyList<GameShare>> ListSharesAsync(string? peerId = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GameShare>>([]);
    public Task<GameShare?> ShareGameAsync(ShareGameRequest request, CancellationToken cancellationToken = default) => Task.FromResult<GameShare?>(null);
    public Task<bool> UnshareGameAsync(string shareId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<IReadOnlyList<TransferOffer>> ListOffersAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TransferOffer>>(Offers.ToList());

    public Task<OfferResult> RespondToOfferAsync(string offerId, bool accept, string? destination, CancellationToken cancellationToken = default)
    {
        Responses.Add((offerId, accept, destination));
        return Task.FromResult(accept ? NextResult : OfferResult.Success);
    }
}

internal static class Games
{
    public static GameEntity Installed(string title, string key, bool server = false) => new()
    {
        Id = Guid.NewGuid(),
        CatalogKey = CatalogKey.Parse(key),
        Title = title,
        State = GameState.Installed,
        HasRecord = true,
        Install = new InstallInfo("C:/Games/" + title, "1.0", TreeHash: "tree:blake3:abc"),
        Sources = server ? [new GameSource(GameSourceKind.Server, "lapis-server", "srv", Guid.NewGuid().ToString())] : [],
    };

    public static GameEntity Catalog(string title, string key) => new()
    {
        CatalogKey = CatalogKey.Parse(key),
        Title = title,
        State = GameState.Available,
        Sources = [new GameSource(GameSourceKind.Depot, "depot", "tool", "1", "Tool"), new GameSource(GameSourceKind.Discover, "steam", "steam", "1", "Steam")],
    };
}
