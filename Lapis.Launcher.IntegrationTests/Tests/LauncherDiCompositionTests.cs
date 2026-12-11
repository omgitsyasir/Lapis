using Lapis.Launcher.Services;
using Lapis.Launcher.Services.Extensions;
using Lapis.SDK.Extensions;
using Lapis.SDK.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Lapis.Launcher.IntegrationTests.Tests;

/// <summary>
/// Catches DI registration drift in the Avalonia launcher's service graph. If someone
/// removes/renames a registration that <c>AddLANCommanderLauncher()</c> promises, these
/// resolves throw and the test fails — well before a runtime crash would surface it.
///
/// Theory rather than a single Fact: each row builds its own ServiceProvider so a single
/// service that hangs/fails on resolve doesn't take the whole graph down with it. Tests
/// are also lighter to schedule across cores.
/// </summary>
public class LauncherDiCompositionTests
{
    [Theory]
    // FilterService is intentionally omitted — defined in Lapis.Launcher.Services
    // but not registered by AddLANCommanderLauncher() and not consumed by the Avalonia
    // launcher today. Add it here once a future change wires it up.
    [InlineData(typeof(GameService))]
    [InlineData(typeof(LibraryService))]
    [InlineData(typeof(InstallService))]
    [InlineData(typeof(ImportService))]
    [InlineData(typeof(AuthenticationService))]
    [InlineData(typeof(CommandLineService))]
    [InlineData(typeof(ProfileService))]
    [InlineData(typeof(PlaySessionService))]
    [InlineData(typeof(SaveService))]
    public void Service_resolves_from_launcher_DI_graph(Type serviceType)
    {
        var services = BuildLauncherServices();

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var instance = scope.ServiceProvider.GetService(serviceType);

        instance.ShouldNotBeNull(
            customMessage: $"{serviceType.Name} must resolve from the launcher DI graph. " +
                           "If this fails, AddLANCommanderLauncher() likely lost a registration.");
    }

    /// <summary>
    /// The launcher registers the install queue as a singleton so its queue survives the whole session. A
    /// singleton that takes scoped services keeps their database context for the session too, which then keeps
    /// serving games as installed after another scope uninstalled them. Scope validation rejects that capture.
    /// </summary>
    [Fact]
    public void Install_queue_resolves_as_a_singleton_without_capturing_scoped_services()
    {
        var services = BuildLauncherServices();
        services.AddSingleton<InstallService>();

        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        sp.GetRequiredService<InstallService>().ShouldNotBeNull();
    }

    /// <summary>
    /// Replicates the Avalonia launcher's <c>App.axaml.cs.ConfigureServices</c> with two swaps:
    /// a scratch records.db in place of the data folder's, and a no-op <see cref="IServerConfigurationRefresher"/>
    /// so no HTTP calls fire during construction.
    /// </summary>
    private static IServiceCollection BuildLauncherServices()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddHttpClient();
        services.AddOptions<Settings.Settings>().Configure(_ => { });
        services.AddSingleton<IServerConfigurationRefresher>(NoopRefresher.Instance);

        services.AddLANCommanderClient<Settings.Settings>();
        // records.db in a scratch file of its own, never the data folder's
        services.AddLANCommanderLauncher(o => o.RecordsPath = Path.Combine(Path.GetTempPath(), $"lapis-di-{Guid.NewGuid():N}.db"));

        return services;
    }

    private sealed class NoopRefresher : IServerConfigurationRefresher
    {
        public static readonly NoopRefresher Instance = new();
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
