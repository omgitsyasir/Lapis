using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

namespace Lapis.SDK.Abstractions;

/// <summary>
/// Extra headers a server needs on every request, such as a reverse proxy's access token in front of it.
/// Requests made through <see cref="IHttpClientFactory"/> can get them from a message handler; this covers the
/// connections that can't: the connection ping, the server configuration fetch and the SignalR hubs.
/// The default adds nothing.
/// </summary>
public interface IServerRequestHeaders
{
    /// <summary>The headers to send with a request to <paramref name="requestUri"/>; empty for hosts that need none.</summary>
    IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri);
}

/// <summary>Adds no headers.</summary>
public sealed class NoServerRequestHeaders : IServerRequestHeaders
{
    public static readonly NoServerRequestHeaders Instance = new();

    public IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri) => [];
}

public static class ServerRequestHeadersExtensions
{
    /// <summary>
    /// Adds the headers for the request's URI that it doesn't already carry. Never throws: a header that can't be
    /// added is skipped, so a bad header never stops a request.
    /// </summary>
    public static void ApplyTo(this IServerRequestHeaders headers, HttpRequestMessage request)
    {
        if (headers == null || request?.RequestUri is not { IsAbsoluteUri: true } uri)
            return;

        foreach (var header in Safe(headers, uri))
        {
            try
            {
                if (!request.Headers.Contains(header.Key))
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            catch
            {
                // Skip a header the request can't carry
            }
        }
    }

    /// <summary>Adds the headers for <paramref name="uri"/> that <paramref name="target"/> doesn't already hold (SignalR's <c>HttpConnectionOptions.Headers</c>).</summary>
    public static void ApplyTo(this IServerRequestHeaders headers, Uri uri, IDictionary<string, string> target)
    {
        if (headers == null || target == null || uri is not { IsAbsoluteUri: true })
            return;

        foreach (var header in Safe(headers, uri))
            if (!target.Keys.Any(k => string.Equals(k, header.Key, StringComparison.OrdinalIgnoreCase)))
                target[header.Key] = header.Value;
    }

    private static IEnumerable<KeyValuePair<string, string>> Safe(IServerRequestHeaders headers, Uri uri)
    {
        IReadOnlyList<KeyValuePair<string, string>> list;

        try
        {
            list = headers.GetHeaders(uri) ?? [];
        }
        catch
        {
            list = [];
        }

        return list.Where(h => !string.IsNullOrWhiteSpace(h.Key) && h.Value != null);
    }
}
