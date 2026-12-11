using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text;
using System.Text.Json;
using Lapis.Launcher.Models;
using Lapis.Launcher.Services.Tests.Helpers;
using Lapis.SDK;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Enums;
using Lapis.SDK.Factories;
using Lapis.SDK.Helpers;
using Lapis.SDK.Models;
using Lapis.SDK.Plugins;
using Lapis.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.Services.Tests.Tests;

/// <summary>
/// Adding a mod whose base game isn't installed has to queue the base game first, under its own id. The queue
/// lives for the whole session while uninstalls run in their own scopes, so it reads through a fresh scope per
/// operation rather than a context that remembers the base game as installed.
/// </summary>
public sealed class InstallServiceBaseGameTests : IDisposable
{
    private static readonly Guid HalfLifeId = Guid.NewGuid();
    private static readonly Guid NaturalSelectionId = Guid.NewGuid();
    private static readonly Guid GoldbergId = Guid.NewGuid();

    private readonly string _installRoot = Path.Combine(Path.GetTempPath(), $"lc-install-base-{Guid.NewGuid():N}");
    private readonly TestRecords _records = new();
    private readonly HttpClient _httpClient;
    private readonly AuthenticationSession _session;
    private ServiceProvider? _services;

    public InstallServiceBaseGameTests()
    {
        Directory.CreateDirectory(_installRoot);

        // Both games as the library sync stored them
        Task.Run(async () =>
        {
            await _records.ImportAsync("Half-Life", HalfLifeId);
            await _records.ImportAsync("Natural Selection", NaturalSelectionId, m => { m.Type = GameType.Mod; m.BaseGameId = HalfLifeId; });
        }).GetAwaiter().GetResult();

        var settings = TestSettingsProvider.Create();
        settings.CurrentValue.Authentication.ServerAddress = new Uri("https://server.test");
        settings.CurrentValue.Authentication.Token = new AuthToken
        {
            AccessToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddHours(1))),
            RefreshToken = "refresh-token",
            Expiration = DateTime.UtcNow.AddHours(1),
        };
        settings.CurrentValue.Games.InstallDirectories = [_installRoot];

        var tokens = new Mock<ITokenProvider>();
        tokens.Setup(p => p.GetToken()).Returns(() => settings.CurrentValue.Authentication.Token);

        _httpClient = new HttpClient(new CatalogHandler(ServerGames()));
        _session = new AuthenticationSession(tokens.Object, settings, NullLogger<AuthenticationSession>.Instance);

        Requests = new ApiRequestFactory(_httpClient, tokens.Object, settings, _session);
        Settings = settings;
    }

    private ApiRequestFactory Requests { get; }
    private ISettingsProvider Settings { get; }

    public void Dispose()
    {
        _services?.Dispose();
        _session.Dispose();
        _httpClient.Dispose();
        _records.DisposeAsync().AsTask().GetAwaiter().GetResult();

        try { Directory.Delete(_installRoot, recursive: true); }
        catch (Exception) { }
    }

    [Fact]
    public async Task Reinstalling_a_mod_after_uninstalling_its_base_game_queues_the_base_game()
    {
        var subject = CreateSubject();
        var halfLifeDirectory = Path.Combine(_installRoot, "Half-Life");

        // Earlier in the session the queue saw Half-Life installed, so the mod went in on its own...
        await SetHalfLifeInstalledAsync(true);
        await ManifestHelper.WriteAsync(new SDK.Models.Manifest.Game { Id = HalfLifeId, Title = "Half-Life" }, halfLifeDirectory);

        await subject.Add(await FindAsync(NaturalSelectionId));

        subject.Queue.Skip(1).Select(i => i.Id).ShouldBe([NaturalSelectionId]);

        // ...then both were uninstalled outside the queue
        subject.Remove(NaturalSelectionId);
        Directory.Delete(halfLifeDirectory, recursive: true);
        await SetHalfLifeInstalledAsync(false);

        await subject.Add(await FindAsync(NaturalSelectionId));

        AssertQueuedInOrder(subject);
    }

    [Fact]
    public async Task A_base_game_carried_in_the_mods_plan_is_queued_as_itself()
    {
        var subject = CreateSubject();

        // The database says Half-Life is installed but its files are gone, so only the plan brings it in
        await SetHalfLifeInstalledAsync(true);

        await subject.Add(await FindAsync(NaturalSelectionId));

        AssertQueuedInOrder(subject);
    }

    [Fact]
    public async Task Loading_dependent_games_brings_in_addons_a_fresh_context_has_not_seen()
    {
        var gameService = new GameService(_records.Store, NullLogger<GameService>.Instance, null!, null!, null!, null!, null!, null!, null!, null!, null!);

        var halfLife = (await _records.Store.GetAsync(HalfLifeId, withDependents: false))!;
        halfLife.DependentGames.ShouldBeEmpty();

        await gameService.LoadDependentGamesAsync(halfLife);

        halfLife.DependentGames.Select(g => g.Id).ShouldBe([NaturalSelectionId]);
    }

    private async Task SetHalfLifeInstalledAsync(bool installed)
    {
        // Each change is its own write, as the UI's scopes do
        var halfLife = (await _records.Store.GetAsync(HalfLifeId))!;
        halfLife.Installed = installed;
        halfLife.InstallDirectory = installed ? Path.Combine(_installRoot, "Half-Life") : null;

        await _records.Store.SaveInstallAsync(halfLife);
    }

    private async Task<Legacy.Game> FindAsync(Guid id)
    {
        return (await _records.Store.GetAsync(id))!;
    }

    private void AssertQueuedInOrder(InstallService subject)
    {
        // The first entry is the placeholder holding the queue busy
        var queued = subject.Queue.Skip(1).ToList();

        queued.Select(i => (i.Id, i.Title, i.ItemType)).ShouldBe(
        [
            (HalfLifeId, "Half-Life", InstallPlanItemType.Game),
            (GoldbergId, "Goldberg", InstallPlanItemType.Redistributable),
            (NaturalSelectionId, "Natural Selection", InstallPlanItemType.Game),
        ]);

        queued[0].InstallDirectory.ShouldBe(Path.Combine(_installRoot, "Half-Life"));
        queued[0].Tasks.ShouldAllBe(t => t.TargetId == HalfLifeId);

        queued[2].InstallDirectory.ShouldBe(Path.Combine(_installRoot, "Half-Life", "ns"));
        queued[2].Tasks.ShouldAllBe(t => t.TargetId == NaturalSelectionId);
    }

    private InstallService CreateSubject()
    {
        // Each queue operation resolves its own GameService, reading records.db afresh
        var services = new ServiceCollection();
        services.AddScoped(_ => new GameService(
            _records.Store, NullLogger<GameService>.Instance,
            null!, null!, null!, null!, null!, null!, null!, null!, null!));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var eventBus = new PluginEventBus(NullLogger<PluginEventBus>.Instance);
        var connection = new Mock<IConnectionClient>();
        connection.Setup(c => c.IsConnected()).Returns(true);

        var toolClient = new ToolClient(NullLogger<ToolClient>.Instance, Settings, Requests, null!);
        var redistributableClient = new RedistributableClient(NullLogger<RedistributableClient>.Instance, Settings, Requests, null!, null!);
        var gameClient = new GameClient(
            NullLogger<GameClient>.Instance, Requests, null!, null!, Settings, connection.Object,
            redistributableClient, null!, null!, null!, toolClient, eventBus, []);

        var subject = new InstallService(
            NullLogger<InstallService>.Instance, _services.GetRequiredService<IServiceScopeFactory>(), gameClient,
            redistributableClient, toolClient, null!, eventBus);

        // Something else is downloading, so Add only queues and never starts an install
        subject.Queue.Add(new InstallQueueGame(new Game { Id = Guid.NewGuid(), Title = "Busy" }) { Status = InstallStatus.Downloading });

        return subject;
    }

    private static Dictionary<Guid, Game> ServerGames() => new()
    {
        [HalfLifeId] = new Game
        {
            Id = HalfLifeId,
            Title = "Half-Life",
            Type = GameType.MainGame,
            Redistributables = [new Redistributable { Id = GoldbergId, Name = "Goldberg" }],
        },
        [NaturalSelectionId] = new Game
        {
            Id = NaturalSelectionId,
            Title = "Natural Selection",
            Type = GameType.Mod,
            BaseGameId = HalfLifeId,
            InstallTo = GameInstallLocation.SubDirectory,
            DirectoryName = "ns",
        },
    };

    /// <summary>Answers <c>/api/Games/{id}</c> from a fixed catalogue; everything else is not found.</summary>
    private sealed class CatalogHandler(Dictionary<Guid, Game> games) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/');

            if (segments is ["api", "Games", var id] && Guid.TryParse(id, out var gameId) && games.TryGetValue(gameId, out var game))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(game), Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
