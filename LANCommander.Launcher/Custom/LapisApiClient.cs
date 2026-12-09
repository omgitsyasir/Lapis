using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.Launcher.Custom.Developer;
using LANCommander.SDK.Services;
using LANCommander.SDK.Factories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// Calls the Lapis server's <c>/api/Custom</c> routes through the SDK's request builder, so they use the
/// signed-in session's token, its refresh, and the configured server address like every other request.
/// Never throws for a server that's unreachable or lacks a route: callers get a <see cref="LapisApiResult{T}"/>
/// saying what happened.
/// </summary>
public sealed class LapisApiClient(IServiceProvider services, ILogger<LapisApiClient> logger, LapisDevTrace? trace = null)
{
    /// <summary>The server writes enums as numbers today; names are accepted too.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    /// <summary>Connected and not in offline mode.</summary>
    public bool IsOnline
    {
        get
        {
            try
            {
                var connection = services.GetService<IConnectionClient>();

                return connection != null && connection.IsConfigured() && !connection.IsOfflineMode() && connection.IsConnected();
            }
            catch
            {
                return false;
            }
        }
    }

    public Task<LapisApiResult<T>> GetAsync<T>(string route, bool authenticated = true, CancellationToken cancellationToken = default) where T : class
        => SendAsync<T>(HttpMethod.Get, route, null, authenticated, cancellationToken);

    public Task<LapisApiResult<T>> PostAsync<T>(string route, object body, CancellationToken cancellationToken = default) where T : class
        => SendAsync<T>(HttpMethod.Post, route, body, true, cancellationToken);

    public Task<LapisApiResult<T>> PutAsync<T>(string route, object body, CancellationToken cancellationToken = default) where T : class
        => SendAsync<T>(HttpMethod.Put, route, body, true, cancellationToken);

    /// <summary>
    /// Downloads a file the server serves, such as an achievement icon; null when it can't, when the
    /// response isn't a success, or when it's an HTML page (a stock server's web UI answering an unknown path).
    /// </summary>
    public async Task<byte[]?> GetBytesAsync(string route, CancellationToken cancellationToken = default)
    {
        var factory = services.GetService<ApiRequestFactory>();

        if (factory == null || !IsOnline)
            return null;

        try
        {
            // The builder buffers the body (and tries it as JSON, harmlessly), so it can be read again as bytes
            var sent = await factory.Create()
                .UseMethod(HttpMethod.Get)
                .UseAuthenticationToken()
                .UseRoute(route)
                .UseCancellationToken(cancellationToken)
                .SendAsync<JsonNode>();

            using var response = sent.Response;

            if (!response.IsSuccessStatusCode)
            {
                logger.LogDebug("Could not download {Route}: {Status}", route, (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentType?.MediaType is { } mediaType && mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogDebug("Could not download {Route}: the server answered with a web page", route);
                return null;
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not download {Route}", route);
            return null;
        }
    }

    private async Task<LapisApiResult<T>> SendAsync<T>(HttpMethod method, string route, object? body, bool authenticated, CancellationToken cancellationToken) where T : class
    {
        var factory = services.GetService<ApiRequestFactory>();

        if (factory == null || !IsOnline)
            return LapisApiResult<T>.Offline();

        try
        {
            var request = factory.Create()
                .UseMethod(method)
                .UseRoute(route)
                .UseCancellationToken(cancellationToken)
                .AddHeader("Accept", "application/json");

            if (authenticated)
                request = request.UseAuthenticationToken();

            if (body != null)
                request = request.AddContent(new StringContent(JsonSerializer.Serialize(body, Json), System.Text.Encoding.UTF8, "application/json"));

            // The builder reads the body as it goes; it's buffered, so it can be read again with our options
            var response = await request.SendAsync<JsonNode>();
            var status = response.Response.StatusCode;

            if (trace?.IsVerbose == true)
                trace.Sync($"{method} {route} -> {(int)status} {status}{(response.Response.Headers.Contains(LapisApi.VersionHeader) ? "" : " (not a Lapis endpoint)")}");

            if (!response.Response.IsSuccessStatusCode)
                return LapisApiResult<T>.Failed(status);

            // A stock server has no /api/Custom routes, but its web UI's fallback answers any unknown path
            // with 200 and an HTML page. Only a Lapis endpoint sets the version header.
            if (!response.Response.Headers.Contains(LapisApi.VersionHeader))
                return LapisApiResult<T>.NotLapis(status);

            var text = await response.Response.Content.ReadAsStringAsync(cancellationToken);

            return LapisApiResult<T>.Ok(status, JsonSerializer.Deserialize<T>(text, Json));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Lapis request {Method} {Route} failed", method, route);
            trace?.Sync($"{method} {route} failed: {ex.Message}");
            return LapisApiResult<T>.Unreachable();
        }
    }
}

/// <summary>The outcome of a Lapis request.</summary>
public sealed class LapisApiResult<T> where T : class
{
    /// <summary>The response's status; null when nothing came back (offline, unreachable).</summary>
    public HttpStatusCode? Status { get; private init; }

    public T? Data { get; private init; }

    public bool Succeeded => Data != null && Status is >= HttpStatusCode.OK and < HttpStatusCode.Ambiguous;

    /// <summary>The server answered but has no such route: a stock LANCommander server, or an older Lapis one.</summary>
    public bool NotSupported => _notLapis || Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed;

    private bool _notLapis;

    /// <summary>Nothing reached the server; worth trying again later.</summary>
    public bool IsTransient => Status == null || (int)Status.Value >= 500 || Status == HttpStatusCode.RequestTimeout;

    internal static LapisApiResult<T> Ok(HttpStatusCode status, T? data) => new() { Status = status, Data = data };

    internal static LapisApiResult<T> Failed(HttpStatusCode status) => new() { Status = status };

    /// <summary>The server answered, but not as a Lapis endpoint (no <see cref="LapisApi.VersionHeader"/>).</summary>
    internal static LapisApiResult<T> NotLapis(HttpStatusCode status) => new() { Status = status, _notLapis = true };

    internal static LapisApiResult<T> Offline() => new();

    internal static LapisApiResult<T> Unreachable() => new();
}
