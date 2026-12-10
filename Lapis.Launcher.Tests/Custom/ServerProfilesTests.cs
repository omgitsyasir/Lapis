using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Servers;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// Server profiles: kept in lapis.db with their secrets protected, the active one mirrored into the settings the
/// SDK reads, and each server's proxy headers sent only to that server.
/// </summary>
public sealed class ServerProfilesTests : IDisposable
{
    private const string ProxyHeader = "X-Pangolin-Access-Token";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-servers-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSettings _settings = new();
    private readonly LapisStore _store;
    private readonly SecretProtector _protector;
    private readonly ServerProfileStore _profiles;

    public ServerProfilesTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _protector = new SecretProtector(Path.Combine(_folder, "Keys", "lapis-secrets.key"), useDpapi: false);
        _profiles = new ServerProfileStore(_store, _protector);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ServerProfileService Service(IServiceProvider? services = null)
        => new(_profiles, _settings, services ?? new ServiceCollection().BuildServiceProvider());

    private static ServerProfile Profile(string url, params ServerProxyHeader[] headers)
        => new() { BaseUrl = ServerProfiles.Normalize(url)!, ProxyHeaders = headers };

    [Fact]
    public void SecretsRoundTripUnderTheKeyFileAndFailSoftly()
    {
        var protectedValue = _protector.Protect("s3cret-token")!;

        Assert.StartsWith("aesgcm:v1:", protectedValue);
        Assert.DoesNotContain("s3cret", protectedValue);
        Assert.Equal("s3cret-token", _protector.Unprotect(protectedValue));
        Assert.NotEqual(protectedValue, _protector.Protect("s3cret-token"));

        // Tampered, another key, or nothing at all: null, never an exception
        var tampered = protectedValue[..^4] + (protectedValue[^4] == 'A' ? "B" : "A") + protectedValue[^3..];
        Assert.Null(_protector.Unprotect(tampered));
        Assert.Null(new SecretProtector(Path.Combine(_folder, "Other", "key"), useDpapi: false).Unprotect(protectedValue));
        Assert.Null(_protector.Unprotect("not-a-protected-value"));
        Assert.Null(_protector.Protect(null));
        Assert.Null(_protector.Unprotect(null));
    }

    [Fact]
    public void SecretsUseDpapiOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var dpapi = new SecretProtector(Path.Combine(_folder, "unused.key"), useDpapi: true);
        var protectedValue = dpapi.Protect("s3cret-token")!;

        Assert.StartsWith("dpapi:v1:", protectedValue);
        Assert.Equal("s3cret-token", dpapi.Unprotect(protectedValue));
        Assert.False(File.Exists(Path.Combine(_folder, "unused.key")));
    }

    [Fact]
    public void ProfilesRoundTripWithSecretsNeverStoredInTheClear()
    {
        var saved = _profiles.Save(Profile("https://games.example.com:8443/lapis",
            new ServerProxyHeader(ProxyHeader, "pangolin-secret", IsSecret: true),
            new ServerProxyHeader("X-Region", "eu-west", IsSecret: false)) with
        {
            DisplayName = "Home",
            Token = new AuthToken { AccessToken = "access-jwt", RefreshToken = "refresh-jwt", Expiration = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        });

        // Read back through a fresh store, so nothing comes from the cache
        var reread = new ServerProfileStore(_store, _protector).Get(saved.Id)!;

        Assert.Equal(saved, reread);
        Assert.Equal("https://games.example.com:8443", reread.ServerKey);
        Assert.Equal("access-jwt", reread.Token!.AccessToken);
        Assert.Equal("pangolin-secret", reread.ProxyHeaders.Single(h => h.IsSecret).Value);

        using var connection = new SqliteConnection($"Data Source={_store.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Token || '|' || ProxyHeaders FROM Lapis_ServerProfiles";
        var raw = (string)command.ExecuteScalar()!;

        Assert.DoesNotContain("pangolin-secret", raw);
        Assert.DoesNotContain("access-jwt", raw);
        Assert.DoesNotContain("refresh-jwt", raw);
        Assert.Contains("eu-west", raw);
    }

    [Fact]
    public void AServerHasOneProfile()
    {
        _profiles.Save(Profile("http://server.lan:1337"));

        Assert.Throws<InvalidOperationException>(() => _profiles.Save(Profile("HTTP://Server.LAN:1337/other/path")));
        _profiles.Save(Profile("http://server.lan:1338"));

        Assert.Equal(2, _profiles.List().Count);
    }

    [Theory]
    [InlineData("", "value")]
    [InlineData("Bad Name", "value")]
    [InlineData("Authorization", "Bearer x")]
    [InlineData("X-API-Version", "2.2.1")]
    [InlineData("X-Lapis-Device-Id", "spoofed")]
    [InlineData("X-Good", "line\r\nX-Injected: 1")]
    public void HeadersThatCantBeSentAreRefused(string name, string value)
    {
        Assert.Throws<ArgumentException>(() => _profiles.Save(Profile("http://server.lan", new ServerProxyHeader(name, value, false))));
        Assert.Empty(_profiles.List());
    }

    [Fact]
    public void AHeaderIsListedOnce()
        => Assert.Throws<ArgumentException>(() => _profiles.Save(Profile("http://server.lan",
            new ServerProxyHeader("X-Token", "a", false), new ServerProxyHeader("x-token", "b", true))));

    [Fact]
    public void ASecretThatCantBeReadBackIsDroppedNotTheProfile()
    {
        var saved = _profiles.Save(Profile("http://server.lan",
            new ServerProxyHeader(ProxyHeader, "secret", IsSecret: true),
            new ServerProxyHeader("X-Region", "eu", IsSecret: false)) with { Token = new AuthToken { AccessToken = "a" } });

        // lapis.db copied to a machine without the key
        var elsewhere = new ServerProfileStore(_store, new SecretProtector(Path.Combine(_folder, "Other", "key"), useDpapi: false)).Get(saved.Id)!;

        Assert.Null(elsewhere.Token);
        Assert.Equal(["X-Region"], elsewhere.ProxyHeaders.Select(h => h.Name));
    }

    [Fact]
    public void TheSettingsServerBecomesTheActiveProfileOnce()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://server.lan:1337");
        _settings.CurrentValue.Authentication.Token = new AuthToken { AccessToken = "access", RefreshToken = "refresh" };
        var service = Service();
        var changes = 0;
        service.ActiveChanged += () => changes++;

        var first = service.SyncFromSettings()!;
        var again = service.SyncFromSettings()!;

        Assert.Equal(first, again);
        Assert.Single(_profiles.List());
        Assert.Equal(first.Id, service.Active!.Id);
        Assert.Equal("server.lan", first.DisplayName);
        Assert.Equal("access", first.Token!.AccessToken);
        Assert.Equal(1, changes);
        Assert.Equal("http://server.lan:1337", service.ActiveServerKey);
    }

    [Fact]
    public void WithNoServerInTheSettingsNothingIsAdded()
    {
        var service = Service();

        Assert.Null(service.SyncFromSettings());
        Assert.Empty(_profiles.List());
        Assert.Null(service.ActiveAddress);
        Assert.Equal("", service.ActiveServerKey);
    }

    [Fact]
    public void SigningOutOfTheActiveServerClearsItsKeptSignIn()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://server.lan");
        _settings.CurrentValue.Authentication.Token = new AuthToken { AccessToken = "access" };
        var service = Service();
        service.SyncFromSettings();

        _settings.CurrentValue.Authentication.Token = new AuthToken();

        Assert.Null(service.SyncFromSettings()!.Token);
    }

    [Fact]
    public async Task SwitchingKeepsTheOldServersSignInAndWritesTheNewOnes()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://home.lan");
        _settings.CurrentValue.Authentication.Token = new AuthToken { AccessToken = "home-1" };
        var service = Service();
        var home = service.SyncFromSettings()!;
        var away = _profiles.Save(Profile("https://away.example.com") with { Token = new AuthToken { AccessToken = "away-1" } });

        // The SDK refreshed home's token since it was last kept
        _settings.CurrentValue.Authentication.Token = new AuthToken { AccessToken = "home-2" };

        await service.ActivateAsync(away.Id);

        Assert.Equal(away.Id, service.Active!.Id);
        Assert.Equal(new Uri("https://away.example.com/"), _settings.CurrentValue.Authentication.ServerAddress);
        Assert.Equal("away-1", _settings.CurrentValue.Authentication.Token.AccessToken);
        Assert.Equal("home-2", _profiles.Get(home.Id)!.Token!.AccessToken);

        await service.ActivateAsync(home.Id);

        Assert.Equal("home-2", _settings.CurrentValue.Authentication.Token.AccessToken);
        Assert.Equal("away-1", _profiles.Get(away.Id)!.Token!.AccessToken);
    }

    [Fact]
    public async Task SwitchingGoesThroughTheTokenProviderSoItsCacheFollows()
    {
        var tokens = new RecordingTokenProvider(_settings);
        var services = new ServiceCollection().AddSingleton<ITokenProvider>(tokens).BuildServiceProvider();
        var service = Service(services);
        var away = _profiles.Save(Profile("https://away.example.com") with { Token = new AuthToken { AccessToken = "away-1" } });

        await service.ActivateAsync(away.Id);

        Assert.Equal("away-1", tokens.Last!.AccessToken);
    }

    [Fact]
    public async Task RemovingTheActiveServerSignsOutOfIt()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://home.lan");
        _settings.CurrentValue.Authentication.Token = new AuthToken { AccessToken = "home" };
        var service = Service();
        var home = service.SyncFromSettings()!;

        Assert.True(await service.RemoveAsync(home.Id));

        Assert.Null(service.Active);
        Assert.Null(_settings.CurrentValue.Authentication.ServerAddress);
        Assert.Null(_settings.CurrentValue.Authentication.Token?.AccessToken);
        Assert.False(await service.RemoveAsync(home.Id));
    }

    [Fact]
    public void RenamingTheActiveServersAddressReachesTheSettings()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://home.lan");
        var service = Service();
        var home = service.SyncFromSettings()!;

        service.Update(home with { BaseUrl = new Uri("https://home.example.com/") });

        Assert.Equal(new Uri("https://home.example.com/"), _settings.CurrentValue.Authentication.ServerAddress);
    }

    [Theory]
    [InlineData("server.lan:1337", "http://server.lan:1337/")]
    [InlineData("https://Games.Example.com/lapis?x=1#y", "https://games.example.com/lapis/")]
    [InlineData("ftp://server.lan", null)]
    [InlineData("", null)]
    [InlineData("http://", null)]
    public void AddressesAreNormalised(string input, string? expected)
        => Assert.Equal(expected, ServerProfiles.Normalize(input)?.ToString());

    [Fact]
    public void ProxyHeadersGoToTheirOwnServerOnlyActiveOrNot()
    {
        _profiles.Save(Profile("https://home.example.com", new ServerProxyHeader(ProxyHeader, "home-token", true)));
        _profiles.Save(Profile("https://away.example.com:8443", new ServerProxyHeader(ProxyHeader, "away-token", true)));
        var headers = new ServerProxyHeaders(_profiles);

        Assert.Equal("home-token", Single(headers, "https://HOME.example.com/api/Games"));
        Assert.Equal("away-token", Single(headers, "https://away.example.com:8443/rpc"));
        Assert.Empty(headers.GetHeaders(new Uri("https://away.example.com/")));     // another port
        Assert.Empty(headers.GetHeaders(new Uri("http://home.example.com/")));      // another scheme
        Assert.Empty(headers.GetHeaders(new Uri("https://api.github.com/repos")));

        static string Single(IServerRequestHeaders h, string uri) => h.GetHeaders(new Uri(uri)).Single(p => p.Key == ProxyHeader).Value;
    }

    [Fact]
    public async Task EveryFactoryClientSendsTheServersProxyHeaders()
    {
        _profiles.Save(Profile("https://home.example.com", new ServerProxyHeader(ProxyHeader, "home-token", true)));
        var capture = new CapturingHandler();
        var handler = new ServerProxyHeadersHandler(new ServerProxyHeaders(_profiles)) { InnerHandler = capture };
        using var client = new HttpClient(handler);

        await client.GetAsync("https://home.example.com/api/Settings");
        await client.GetAsync("https://cdn.steamstatic.com/image.jpg");

        Assert.Equal("home-token", capture.Requests[0].Headers.GetValues(ProxyHeader).Single());
        Assert.False(capture.Requests[1].Headers.Contains(ProxyHeader));
    }

    [Fact]
    public void ProxyHeadersFollowAnEditWithoutARestart()
    {
        var home = _profiles.Save(Profile("https://home.example.com", new ServerProxyHeader(ProxyHeader, "old", true)));
        var headers = new ServerProxyHeaders(_profiles);
        Assert.Equal("old", headers.GetHeaders(new Uri("https://home.example.com/")).Single().Value);

        _profiles.Save(home with { ProxyHeaders = [new ServerProxyHeader(ProxyHeader, "new", true)] });

        Assert.Equal("new", headers.GetHeaders(new Uri("https://home.example.com/")).Single().Value);
    }

    [Fact]
    public void TheActiveAddressFallsBackToTheSettingsWithoutProfiles()
    {
        _settings.CurrentValue.Authentication.ServerAddress = new Uri("http://legacy.lan");
        var withoutProfiles = new ServiceCollection().AddSingleton<ISettingsProvider>(_settings).BuildServiceProvider();

        Assert.Equal(new Uri("http://legacy.lan"), ServerProfileService.ActiveAddressOf(withoutProfiles));
        Assert.Null(ServerProfileService.ActiveAddressOf(null));
    }

    private sealed class FakeSettings : ISettingsProvider
    {
        public Lapis.SDK.Models.Settings CurrentValue { get; } = new();

        public void Update(System.Action<Lapis.SDK.Models.Settings> patch) => patch(CurrentValue);
    }

    private sealed class RecordingTokenProvider(ISettingsProvider settings) : ITokenProvider
    {
        public AuthToken? Last { get; private set; }

        public void SetToken(AuthToken token)
        {
            Last = token;
            settings.Update(s => s.Authentication.Token = token);
        }

        public AuthToken GetToken() => Last ?? settings.CurrentValue.Authentication.Token;
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
