using System.Net;
using System.Net.Sockets;
using System.Text;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Clients;
using Lapis.SDK.Models;
using Lapis.SDK.Providers;
using Lapis.SDK.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.SDK.Tests.Clients;

/// <summary>
/// <see cref="IServerRequestHeaders"/>: a server's extra headers (a reverse proxy's token) reach the connections
/// that bypass <c>IHttpClientFactory</c>, and the SDK copes with no server configured at all.
/// </summary>
public class ServerRequestHeadersTests
{
    const string ProxyHeader = "X-Pangolin-Access-Token";

    [Fact]
    public void ApplyToAddsHeadersTheRequestDoesNotAlreadyCarry()
    {
        var headers = new FixedHeaders(("X-One", "1"), ("X-Two", "2"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://games.example.com/api/Games");
        request.Headers.TryAddWithoutValidation("X-Two", "kept");

        headers.ApplyTo(request);

        Assert.Equal("1", request.Headers.GetValues("X-One").Single());
        Assert.Equal("kept", request.Headers.GetValues("X-Two").Single());
    }

    [Fact]
    public void ApplyToNeverThrowsOverAHeaderProvider()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://games.example.com/");

        new ThrowingHeaders().ApplyTo(request);
        new FixedHeaders(("", "blank name"), ("X-Null", null!)).ApplyTo(request);

        Assert.Empty(request.Headers);
    }

    [Fact]
    public void ApplyToSkipsARequestWithoutAnAbsoluteUri()
    {
        var headers = new FixedHeaders(("X-One", "1"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/relative");

        headers.ApplyTo(request);

        Assert.False(request.Headers.Contains("X-One"));
    }

    [Fact]
    public void ApplyToADictionaryKeepsExistingKeysWhateverTheirCase()
    {
        var headers = new FixedHeaders((ProxyHeader, "from-provider"), ("X-New", "added"));
        var target = new Dictionary<string, string> { [ProxyHeader.ToLowerInvariant()] = "already-set" };

        headers.ApplyTo(new Uri("https://games.example.com/rpc"), target);

        Assert.Equal("already-set", target[ProxyHeader.ToLowerInvariant()]);
        Assert.False(target.ContainsKey(ProxyHeader));
        Assert.Equal("added", target["X-New"]);
    }

    [Fact]
    public void HeadersAreAskedForTheRequestsOwnUri()
    {
        var headers = new PerHostHeaders("games.example.com", (ProxyHeader, "secret"));
        using var toServer = new HttpRequestMessage(HttpMethod.Get, "https://games.example.com/api/Games");
        using var elsewhere = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos");

        headers.ApplyTo(toServer);
        headers.ApplyTo(elsewhere);

        Assert.True(toServer.Headers.Contains(ProxyHeader));
        Assert.False(elsewhere.Headers.Contains(ProxyHeader));
    }

    [Fact]
    public async Task PingSendsTheServersHeaders()
    {
        await using var server = new OneRequestServer(request =>
        {
            var pingId = request.Headers["X-Ping"];

            return $"HTTP/1.1 200 OK\r\nX-Pong: {new string(pingId.Reverse().ToArray())}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        });

        var client = new ConnectionClient(
            NullLogger<ConnectionClient>.Instance, null!, null!, null!, null!,
            new FixedHeaders((ProxyHeader, "secret")));

        var online = await client.PingAsync(server.Address);
        var request = await server.Request;

        Assert.True(online);
        Assert.Equal("secret", request.Headers[ProxyHeader]);
    }

    [Fact]
    public async Task ServerConfigurationRefreshSendsTheServersHeaders()
    {
        await using var server = new OneRequestServer(_ =>
        {
            const string body = """{"Launcher":{"Motd":"Hello"}}""";

            return $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
        });

        var file = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:ServerAddress"] = server.Address.ToString() })
            .Build();

        var source = new ServerConfigurationSource
        {
            Configuration = file,
            RequestHeaders = () => new FixedHeaders((ProxyHeader, "secret")),
        };

        using var provider = new ServerConfigurationProvider(source);

        await provider.RefreshAsync();
        var request = await server.Request;

        Assert.Equal("/api/Settings", request.Path);
        Assert.Equal("secret", request.Headers[ProxyHeader]);
        Assert.True(provider.TryGet("Launcher:Motd", out var motd));
        Assert.Equal("Hello", motd);
    }

    [Fact]
    public void ServerUrlsAreNullWithNoServerConfigured()
    {
        var connection = new NoServerConnectionClient();
        var media = new MediaClient(null!, connection, null!);
        var profile = new ProfileClient(null!, NullLogger<ProfileClient>.Instance, connection);
        var item = new Media { Id = Guid.NewGuid(), FileId = Guid.NewGuid() };

        Assert.Null(media.GetAbsoluteUrl(item));
        Assert.Null(media.GetAbsoluteStreamUrl(item));
        Assert.Null(media.GetAbsoluteThumbnailUrl(item));
        Assert.Null(profile.GetAvatarUri("alice"));
    }

    [Fact]
    public void ServerUrlsUseTheConfiguredServer()
    {
        var connection = new NoServerConnectionClient { Address = new Uri("https://games.example.com/") };
        var media = new MediaClient(null!, connection, null!);
        var item = new Media { Id = Guid.NewGuid(), FileId = Guid.NewGuid() };

        Assert.Equal($"https://games.example.com/api/Media/{item.Id}/Stream", media.GetAbsoluteStreamUrl(item));
    }

    sealed class FixedHeaders(params (string Name, string Value)[] headers) : IServerRequestHeaders
    {
        public IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri)
            => headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value)).ToList();
    }

    sealed class PerHostHeaders(string host, params (string Name, string Value)[] headers) : IServerRequestHeaders
    {
        public IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri)
            => string.Equals(requestUri.Host, host, StringComparison.OrdinalIgnoreCase)
                ? headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value)).ToList()
                : [];
    }

    sealed class ThrowingHeaders : IServerRequestHeaders
    {
        public IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri) => throw new InvalidOperationException("broken");
    }

    sealed class NoServerConnectionClient : IConnectionClient
    {
        public Uri? Address { get; init; }

        public event EventHandler? OnConnect { add { } remove { } }
        public event EventHandler? OnDisconnect { add { } remove { } }
        public event EventHandler? OnServerAddressChanged { add { } remove { } }
        public event EventHandler? OnOfflineModeEnabled { add { } remove { } }

        public bool IsConnected() => false;
        public bool IsConfigured() => false;
        public bool IsOfflineMode() => true;
        public bool HasServerAddress() => Address != null;
        public Uri GetServerAddress() => Address!;
        public Task UpdateServerAddressAsync(string address) => Task.CompletedTask;
        public Task UpdateServerAddressAsync(Uri address) => Task.CompletedTask;
        public Task<bool> ConnectAsync() => Task.FromResult(false);
        public Task<bool> DisconnectAsync() => Task.FromResult(false);
        public Task EnableOfflineModeAsync() => Task.CompletedTask;
        public Task<bool> PingAsync(Uri? serverAddress = null) => Task.FromResult(false);
    }

    sealed record CapturedRequest(string Method, string Path, Dictionary<string, string> Headers);

    /// <summary>A loopback HTTP server that answers one request and records it.</summary>
    sealed class OneRequestServer : IAsyncDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(10));

        public Uri Address { get; }
        public Task<CapturedRequest> Request { get; }

        public OneRequestServer(Func<CapturedRequest, string> respond)
        {
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            Request = ServeAsync(respond);
        }

        async Task<CapturedRequest> ServeAsync(Func<CapturedRequest, string> respond)
        {
            using var client = await _listener.AcceptTcpClientAsync(_timeout.Token);
            var stream = client.GetStream();
            var buffer = new List<byte>();
            var chunk = new byte[4096];

            while (!Encoding.ASCII.GetString(buffer.ToArray()).Contains("\r\n\r\n"))
            {
                var read = await stream.ReadAsync(chunk, _timeout.Token);

                if (read == 0)
                    break;

                buffer.AddRange(chunk.Take(read));
            }

            var head = Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n\r\n")[0].Split("\r\n");
            var requestLine = head[0].Split(' ');
            var headers = head.Skip(1)
                .Select(line => line.Split(':', 2))
                .Where(parts => parts.Length == 2)
                .GroupBy(parts => parts[0].Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);

            var request = new CapturedRequest(requestLine[0], requestLine[1], headers);

            await stream.WriteAsync(Encoding.UTF8.GetBytes(respond(request)), _timeout.Token);
            await stream.FlushAsync(_timeout.Token);

            return request;
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();

            try
            {
                await Request;
            }
            catch
            {
                // The test already reported what went wrong
            }

            _timeout.Dispose();
        }
    }
}
