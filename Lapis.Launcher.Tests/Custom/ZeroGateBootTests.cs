using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Lapis.Launcher.Custom.Boot;
using Lapis.Launcher.Tests.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>
/// Zero-gate boot: with Lapis running the launcher opens on the library whatever the server state, and signing
/// out or an expired session keeps it there. Without Lapis (the fixtures), upstream's gate is unchanged.
/// </summary>
public class ZeroGateBootTests
{
    private static AuthenticationRecoveryTests.RecoveryFixture Fixture(bool hasCredentials = true, bool hasServer = true)
        => new(hasCredentials, hasServer, services => services.AddSingleton<LapisBoot>());

    [AvaloniaFact]
    public async Task With_no_server_it_opens_the_library_offline_without_a_connection_attempt()
    {
        await using var fixture = Fixture(hasServer: false);

        await fixture.ViewModel.InitializeAsync();

        Assert.Same(fixture.ViewModel.ShellViewModel, fixture.ViewModel.CurrentView);
        Assert.True(fixture.ViewModel.ShellViewModel.IsOfflineMode);
        Assert.Equal(0, fixture.Connection.PingAttempts);
        Assert.Equal(0, fixture.Handler.RequestCount);

        var boot = LapisBoot.For(GetServices(fixture))!;
        Assert.Equal(LapisConnectionState.None, boot.State);
        Assert.True(boot.LibraryShown);
    }

    [AvaloniaFact]
    public async Task An_unreachable_server_without_a_sign_in_opens_the_library_offline()
    {
        await using var fixture = Fixture(hasCredentials: false);
        fixture.Connection.ServerOnline = false;

        await fixture.ViewModel.InitializeAsync();

        Assert.Same(fixture.ViewModel.ShellViewModel, fixture.ViewModel.CurrentView);
        Assert.Equal(LapisConnectionState.Offline, LapisBoot.For(GetServices(fixture))!.State);
    }

    [AvaloniaFact]
    public async Task A_reachable_server_without_a_sign_in_opens_the_library_signed_out()
    {
        await using var fixture = Fixture(hasCredentials: false);

        await fixture.ViewModel.InitializeAsync();

        Assert.Same(fixture.ViewModel.ShellViewModel, fixture.ViewModel.CurrentView);
        Assert.Equal(LapisConnectionState.SignedOut, LapisBoot.For(GetServices(fixture))!.State);
    }

    [AvaloniaFact]
    public async Task An_expired_session_keeps_the_library_open_signed_out()
    {
        // Upstream's own offline path (a saved server and sign-in, unreachable at start)
        await using var fixture = Fixture();
        fixture.Connection.ServerOnline = false;
        await fixture.ViewModel.InitializeAsync();
        var boot = LapisBoot.For(GetServices(fixture))!;
        Assert.Equal(LapisConnectionState.Offline, boot.State);

        await Assert.ThrowsAnyAsync<System.Exception>(() =>
            fixture.Requests.Create().UseAuthenticationToken().UseRoute("/api/Depot").GetAsync<string[]>());
        Dispatcher.UIThread.RunJobs();

        Assert.Same(fixture.ViewModel.ShellViewModel, fixture.ViewModel.CurrentView);
        Assert.Equal(LapisConnectionState.SignedOut, boot.State);
        Assert.Equal("Your session expired.", boot.SignedOutReason);
    }

    [AvaloniaFact]
    public async Task Sign_in_and_server_selection_lead_back_to_the_library()
    {
        await using var fixture = Fixture(hasServer: false);
        await fixture.ViewModel.InitializeAsync();
        var boot = LapisBoot.For(GetServices(fixture))!;

        boot.ShowConnectServer();
        Assert.Same(fixture.ViewModel.ServerSelectionViewModel, fixture.ViewModel.CurrentView);

        boot.BackToLibrary();
        Assert.Same(fixture.ViewModel.ShellViewModel, fixture.ViewModel.CurrentView);
    }

    private static System.IServiceProvider GetServices(AuthenticationRecoveryTests.RecoveryFixture fixture) => fixture.Services;
}
