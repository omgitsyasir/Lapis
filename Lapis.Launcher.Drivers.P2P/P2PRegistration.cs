using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Drivers.P2P.Rpc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lapis.Launcher.Drivers.P2P;

public static class P2PRegistration
{
    /// <summary>
    /// The sidecar, its service, the swarm acquisition driver, peer save sync and the co-op bridge. The caller
    /// registers <see cref="P2POptions"/> and <see cref="P2PSaveSyncOptions"/> (and optionally an
    /// <see cref="IDaemonLauncher"/> / <see cref="IRpcConnector"/>, for tests); the rest is the real thing.
    /// </summary>
    public static IServiceCollection AddLapisP2PDriver(this IServiceCollection services)
    {
        services.TryAddSingleton<IDaemonLauncher>(sp => new ProcessDaemonLauncher(sp.GetService<Microsoft.Extensions.Logging.ILogger<P2PDaemon>>()));
        services.TryAddSingleton<IRpcConnector, LocalRpcConnector>();
        services.TryAddSingleton<IDiskSpace, DriveDiskSpace>();
        services.TryAddSingleton<P2PServiceOptions>();
        services.TryAddSingleton<P2PDaemon>();
        services.TryAddSingleton<P2PService>();
        services.TryAddSingleton<IP2PService>(sp => sp.GetRequiredService<P2PService>());
        services.TryAddSingleton<P2PAcquisitionDriver>();
        services.AddSingleton<IAcquisitionDriver>(sp => sp.GetRequiredService<P2PAcquisitionDriver>());
        services.TryAddSingleton<P2PSaveSyncProvider>();
        services.AddSingleton<ISaveSyncProvider>(sp => sp.GetRequiredService<P2PSaveSyncProvider>());
        services.TryAddSingleton<P2PCoopBridge>();
        services.TryAddSingleton<ICoopBridge>(sp => sp.GetRequiredService<P2PCoopBridge>());
        return services;
    }
}
