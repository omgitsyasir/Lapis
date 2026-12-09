using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts.Devices;
using LANCommander.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Devices;

/// <summary>
/// Adds the <see cref="LapisDeviceHeaders"/> to every request the launcher sends to its server (only there:
/// other hosts, such as GitHub or Steam, never see the device's name). Added to every HttpClient through
/// <c>ConfigureHttpClientDefaults</c>, like the save transfer observer. A stock server ignores them.
/// </summary>
public sealed class LapisDeviceHeadersHandler(IServiceProvider services) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            if (IsToServer(request.RequestUri, ServerAddress()) && services.GetService<LapisDevice>() is { } device)
                Apply(request, device.DeviceId, device.Name);
        }
        catch
        {
            // Never stop a request over a header
        }

        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>Sets the headers a request doesn't already carry.</summary>
    public static void Apply(HttpRequestMessage request, Guid deviceId, string name)
    {
        var headers = request.Headers;

        if (!headers.Contains(LapisDeviceHeaders.Id))
            headers.TryAddWithoutValidation(LapisDeviceHeaders.Id, deviceId.ToString());

        if (!headers.Contains(LapisDeviceHeaders.Name))
            headers.TryAddWithoutValidation(LapisDeviceHeaders.Name, Uri.EscapeDataString(name));

        if (!headers.Contains(LapisDeviceHeaders.Os))
            headers.TryAddWithoutValidation(LapisDeviceHeaders.Os, Ascii(LapisDevice.Os));

        if (!headers.Contains(LapisDeviceHeaders.LauncherVersion))
            headers.TryAddWithoutValidation(LapisDeviceHeaders.LauncherVersion, LapisDevice.LauncherVersion);
    }

    /// <summary>Whether <paramref name="uri"/> goes to the same scheme, host and port as the server address.</summary>
    public static bool IsToServer(Uri? uri, Uri? server)
        => uri is { IsAbsoluteUri: true } && server is { IsAbsoluteUri: true }
           && string.Equals(uri.GetLeftPart(UriPartial.Authority), server.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    private Uri? ServerAddress()
    {
        try
        {
            return services.GetService<ISettingsProvider>()?.CurrentValue.Authentication.ServerAddress;
        }
        catch
        {
            return null;
        }
    }

    private static string Ascii(string value)
    {
        var chars = value.ToCharArray();

        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is < ' ' or > '~')
                chars[i] = '?';
        }

        return new string(chars);
    }
}
