using System;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>The active server profile's key (else the settings' server), for records.db's server catalog.</summary>
public sealed class ProfileServerKeySource(IServiceProvider services) : IServerKeySource
{
    public string Current
    {
        get
        {
            try
            {
                return services.GetService<ServerProfileService>()?.ActiveServerKey
                       ?? ServerCatalogWriter.ServerKey(ServerProfileService.ActiveAddressOf(services));
            }
            catch
            {
                return "";
            }
        }
    }
}
