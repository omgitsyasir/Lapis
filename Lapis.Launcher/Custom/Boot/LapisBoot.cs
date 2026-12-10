using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.ViewModels;
using Lapis.SDK.Services;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Custom.Boot;

/// <summary>How the launcher stands with its server.</summary>
public enum LapisConnectionState
{
    /// <summary>No server added: this computer's games only.</summary>
    None,

    /// <summary>A server is added but can't be reached.</summary>
    Offline,

    /// <summary>The server is known (maybe reachable) but there's no valid sign-in.</summary>
    SignedOut,

    /// <summary>Signed in to a reachable server.</summary>
    Online,
}

/// <summary>
/// Zero-gate boot: the launcher opens on the library whatever its server state, never on the server or sign-in
/// screen. Hooked (<c>CUSTOM:</c>) into <c>MainWindowViewModel</c>: <see cref="TryEnterLibraryAsync"/> where
/// upstream would show server selection (no server) or sign-in (no valid session), <see cref="TryHandleSessionExpired"/>
/// and <see cref="TryHandleLogout"/>, which keep the library open signed out instead of going back to sign-in.
/// Sign-in and server selection are still upstream's screens, reached from the library
/// (<see cref="ShowSignIn"/>, <see cref="ShowConnectServer"/>) and left with <see cref="BackToLibrary"/>.
/// Not registered in the fixtures, where upstream's gate stays.
/// </summary>
public sealed class LapisBoot(IServiceProvider services, ILogger<LapisBoot>? logger = null) : IDisposable
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly List<IDisposable> _subscriptions = new();
    private MainWindowViewModel? _main;
    private LapisConnectionState _state = LapisConnectionState.None;

    public LapisConnectionState State => _state;

    /// <summary>Why the player is signed out, when it's worth saying (a session that expired).</summary>
    public string? SignedOutReason { get; private set; }

    /// <summary>Whether the library has been shown this run, so there's somewhere to go back to.</summary>
    public bool LibraryShown { get; private set; }

    /// <summary>The active server's name, for the banner.</summary>
    public string? ServerName
    {
        get
        {
            var profiles = services.GetService<ServerProfileService>();

            if (profiles?.Active is { } active)
                return string.IsNullOrWhiteSpace(active.DisplayName) ? active.BaseUrl.Host : active.DisplayName;

            return ServerProfileService.ActiveAddressOf(services)?.Host;
        }
    }

    /// <summary>Raised on the UI thread when <see cref="State"/>, <see cref="LibraryShown"/> or the reason change.</summary>
    public event Action? Changed;

    /// <summary>The boot behind the app's services, when Lapis is running (not in the fixtures).</summary>
    public static LapisBoot? Current => For(App.Services);

    /// <summary>The boot registered in <paramref name="services"/>, if any.</summary>
    public static LapisBoot? For(IServiceProvider? services) => services?.GetService<LapisBoot>();

    public void Start()
    {
        if (_subscriptions.Count > 0 || services.GetService<IPluginEventBus>() is not { } bus)
            return;

        _subscriptions.Add(bus.Subscribe<UserLoggedInEvent>((_, _) => { SetState(LapisConnectionState.Online, null); return Task.CompletedTask; }));
    }

    /// <summary>
    /// The no-gate path: opens the library in offline mode with <paramref name="state"/> instead of the screen
    /// upstream would show. False when Lapis isn't running, so upstream's gate goes on.
    /// </summary>
    public static async Task<bool> TryEnterLibraryAsync(MainWindowViewModel main, IServiceProvider services, LapisConnectionState state)
    {
        if (For(services) is not { } boot)
            return false;

        await boot.EnterLibraryAsync(main, state);
        return true;
    }

    /// <summary>Session expired while the library is open: stay in it, signed out. False before then.</summary>
    public static bool TryHandleSessionExpired(MainWindowViewModel main, IServiceProvider services)
        => For(services) is { LibraryShown: true } boot && boot.StaySignedOut(main, "Your session expired.");

    /// <summary>Signed out from the library: stay in it.</summary>
    public static bool TryHandleLogout(MainWindowViewModel main, IServiceProvider services)
        => For(services) is { LibraryShown: true } boot && boot.StaySignedOut(main, null);

    public async Task EnterLibraryAsync(MainWindowViewModel main, LapisConnectionState state)
    {
        _main = main;

        _logger.LogInformation("[Boot] Opening the library ({State})", state);

        main.SplashViewModel.UpdateStatus("Loading library...");
        main.ShellViewModel.SetOfflineMode(state != LapisConnectionState.Online);
        await main.ShellViewModel.InitializeAsync();
        main.CurrentView = main.ShellViewModel;

        LibraryShown = true;
        SetState(state, null);
    }

    /// <summary>Opens upstream's sign-in screen for the active server.</summary>
    public async Task ShowSignIn()
    {
        if (_main is not { } main)
            return;

        var address = ServerProfileService.ActiveAddressOf(services);

        if (address == null)
        {
            ShowConnectServer();
            return;
        }

        main.LoginViewModel.ServerAddress = address.ToString();
        main.LoginViewModel.IsServerOffline = false;
        main.LoginViewModel.StatusMessage = string.Empty;
        main.LoginViewModel.HasError = false;
        main.CurrentView = main.LoginViewModel;

        try
        {
            if (services.GetService<IConnectionClient>() is { } connection && !connection.IsConnected())
                await connection.UpdateServerAddressAsync(address.ToString());

            await main.LoginViewModel.LoadAuthenticationProvidersAsync();
        }
        catch (Exception ex)
        {
            main.LoginViewModel.IsServerOffline = true;
            _logger.LogWarning(ex, "[Boot] The server couldn't be reached for sign-in");
        }
    }

    /// <summary>
    /// After switching servers (Settings → Servers): goes online with the server's kept sign-in, else opens sign-in
    /// for it. The library stays open either way.
    /// </summary>
    public async Task ConnectActiveAsync()
    {
        if (_main is not { } main)
            return;

        var shell = main.ShellViewModel;

        if (shell.GoOfflineCommand.CanExecute(null))
            shell.GoOfflineCommand.Execute(null);

        SetState(LapisConnectionState.Offline, null);

        var token = services.GetService<ServerProfileService>()?.Active?.Token;

        if (!string.IsNullOrEmpty(token?.AccessToken) || !string.IsNullOrEmpty(token?.RefreshToken))
        {
            try
            {
                if (services.GetService<IConnectionClient>() is { } connection && ServerProfileService.ActiveAddressOf(services) is { } address)
                    await connection.UpdateServerAddressAsync(address);

                await shell.TryGoOnlineCommand.ExecuteAsync(null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Boot] Couldn't go online with the server's kept sign-in");
            }

            if (!shell.IsOfflineMode)
            {
                SetState(LapisConnectionState.Online, null);
                return;
            }
        }

        SetState(LapisConnectionState.SignedOut, null);
        await ShowSignIn();
    }

    /// <summary>The active server was removed: the library goes on with this computer's games.</summary>
    public void OnActiveServerRemoved()
    {
        if (_main?.ShellViewModel is { } shell && shell.GoOfflineCommand.CanExecute(null))
            shell.GoOfflineCommand.Execute(null);

        SetState(LapisConnectionState.None, null);
    }

    /// <summary>Opens upstream's server selection.</summary>
    public void ShowConnectServer()
    {
        if (_main is { } main)
            main.CurrentView = main.ServerSelectionViewModel;
    }

    /// <summary>Back from sign-in or server selection to the library, when it's been shown.</summary>
    public void BackToLibrary()
    {
        if (_main is { } main && LibraryShown)
            main.CurrentView = main.ShellViewModel;
    }

    /// <summary>
    /// Follows the main window's view (hooked in <c>OnCurrentViewChanged</c>): the library shown in upstream's own
    /// paths counts too, online or offline.
    /// </summary>
    public void OnViewChanged(MainWindowViewModel main, ViewModelBase view)
    {
        _main = main;

        if (view is not ShellViewModel shell)
        {
            Raise();
            return;
        }

        LibraryShown = true;

        if (!shell.IsOfflineMode)
            SetState(LapisConnectionState.Online, null);
        else if (_state is LapisConnectionState.Online or LapisConnectionState.None && ServerProfileService.ActiveAddressOf(services) != null)
            SetState(LapisConnectionState.Offline, null);
        else
            Raise();
    }

    private bool StaySignedOut(MainWindowViewModel main, string? reason)
    {
        _main = main;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (main.ShellViewModel.GoOfflineCommand.CanExecute(null))
                    main.ShellViewModel.GoOfflineCommand.Execute(null);

                main.CurrentView = main.ShellViewModel;

                if (services.GetService<IConnectionClient>() is { } connection)
                    await connection.DisconnectAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Boot] Couldn't finish going offline after signing out");
            }
        });

        SetState(LapisConnectionState.SignedOut, reason);
        return true;
    }

    internal void SetState(LapisConnectionState state, string? reason)
    {
        if (_state == state && SignedOutReason == reason)
        {
            Raise();
            return;
        }

        _state = state;
        SignedOutReason = reason;
        Raise();
    }

    private void Raise()
    {
        if (Changed is not { } changed)
            return;

        if (Dispatcher.UIThread.CheckAccess())
            changed();
        else
            Dispatcher.UIThread.Post(() => changed());
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _subscriptions.Clear();
    }
}
