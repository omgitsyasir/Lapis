using LANCommander.Launcher.Custom.CloudSync;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// The fork's single registration entry point, called from <c>App.ConfigureServices</c>
/// before <c>AddLauncherPlugins()</c>.
/// </summary>
public static class CustomServices
{
    public static IServiceCollection AddCustomClient(this IServiceCollection services)
    {
        // Cloud save status: the tracker follows launches through plugin events, and the handler
        // watches every /api/Saves/ request for the transfer results the SDK only logs.
        services.AddSingleton<CloudSyncTracker>();
        services.AddTransient<SaveTransferObserverHandler>();
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler<SaveTransferObserverHandler>());

        return services;
    }
}
