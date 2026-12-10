using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Lapis.SDK.Abstractions;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>
/// The launcher's <see cref="IServerRequestHeaders"/>: a request to any added server (not only the active one, so
/// another server can be pinged before switching) gets that profile's proxy headers. Other hosts get none.
/// </summary>
public sealed class ServerProxyHeaders(ServerProfileStore profiles) : IServerRequestHeaders
{
    public IReadOnlyList<KeyValuePair<string, string>> GetHeaders(Uri requestUri)
    {
        if (requestUri is not { IsAbsoluteUri: true })
            return [];

        var profile = profiles.FindByAddress(requestUri);

        return profile == null || profile.ProxyHeaders.Count == 0
            ? []
            : profile.ProxyHeaders.Select(h => new KeyValuePair<string, string>(h.Name, h.Value)).ToList();
    }
}

/// <summary>
/// Adds <see cref="ServerProxyHeaders"/> to every request made through <c>IHttpClientFactory</c> (added to all of
/// them with <c>ConfigureHttpClientDefaults</c>). The SDK's own connections outside the factory take them from
/// <see cref="IServerRequestHeaders"/> directly.
/// </summary>
public sealed class ServerProxyHeadersHandler(IServerRequestHeaders headers) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        headers.ApplyTo(request);

        return base.SendAsync(request, cancellationToken);
    }
}
