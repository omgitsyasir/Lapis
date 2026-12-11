using Lapis.SDK.Enums;
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Features;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels.Packaging;
using Lapis.Launcher.ViewModels.Components;
using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services;
using Lapis.Launcher.Services.Import;
using Lapis.Launcher.Services.Plugins;
using LANCommander.Interposer;
using Lapis.Launcher.Services.Interposer;
using Lapis.SDK.Providers;
using Lapis.Launcher.Settings.Enums;
using Lapis.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.ViewModels;

public partial class ShellViewModel : ViewModelBase
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<ShellViewModel> _logger;
    private readonly INavigationService _navigationService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContentViewTitle))]
    [NotifyPropertyChangedFor(nameof(IsTitlebarTinted))]
    private ViewModelBase? _contentView;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoOnline))]
    private bool _isOfflineMode;

    public string ContentViewTitle => ContentView switch
    {
        FeaturePageViewModel page => page.PageTitle,
        SettingsViewModel _      => "Settings",
        PluginsViewModel _       => "Plugins",
        DownloadQueueViewModel _ => "Downloads",
        VerifyFilesViewModel _   => "Verify Files",
        PackagingWizardViewModel _ => "Package a Game",
        _ => string.Empty
    };
    public bool IsTitlebarTinted => true;

    /// <summary>
    /// Which left rail sits beside the content: the one feature rail (Library, Discover, Depot, Peers, Downloads)
    /// beside every page of the six archetypes, so it stays put while the content beside it changes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRailVisible))]
    private ShellRail _rail;

    /// <summary>The rail entry that's lit (a game's page keeps the entry it was opened from).</summary>
    [ObservableProperty]
    private FeatureNav _activeNav = FeatureNav.Library;

    public bool IsRailVisible => Rail != ShellRail.None;

    /// <summary>The Depot entry is offered only once a server is added: Local is a complete state without one.</summary>
    public bool HasServer => Custom.Servers.ServerProfileService.ActiveAddressOf(_serviceProvider) != null;

    /// <summary>The page navigation, routing and the one game page (Phase 4).</summary>
    public FeatureNavigator Features { get; private set; } = null!;

    private ShellRail ResolveRail(ViewModelBase? view) => view is FeaturePageViewModel ? ShellRail.Features : ShellRail.None;

    partial void OnContentViewChanged(ViewModelBase? oldValue, ViewModelBase? newValue)
    {
        Rail = ResolveRail(newValue);

        if (newValue is FeaturePageViewModel page)
            ActiveNav = page.Nav;

        // Navigating away from the wizard ends any capture in progress. A forgotten session
        // would otherwise keep workers injecting into the user's machine indefinitely.
        // This only fires when the view actually changed, so the new view is never the wizard.
        if (oldValue is PackagingWizardViewModel wizard)
            _ = wizard.ShutdownAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSyncing))]
    [NotifyPropertyChangedFor(nameof(IsImportIndeterminate))]
    [NotifyPropertyChangedFor(nameof(ImportProgress))]
    private bool _isImportRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImportIndeterminate))]
    [NotifyPropertyChangedFor(nameof(ImportProgress))]
    private int _importIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImportIndeterminate))]
    [NotifyPropertyChangedFor(nameof(ImportProgress))]
    private int _importTotal;

    public bool IsSyncing => IsImportRunning;

    public bool IsImportIndeterminate => IsImportRunning && ImportTotal == 0;

    public double ImportProgress => ImportTotal > 0 ? (double)ImportIndex / ImportTotal : 0;

    [ObservableProperty]
    private bool _isCheckingConnection;
    public bool CanGoOnline => IsOfflineMode && !IsCheckingConnection;

    public bool ShowsUpstreamConnection => Custom.Boot.LapisBoot.Current == null; // CUSTOM: Lapis's ConnectionStatusView replaces the offline pill and footer icon (Custom/Boot/)

    [ObservableProperty]
    private bool _areUserLibrariesEnabled = true;

    /// <summary>The network relay runs through the Interposer, which is Windows only.</summary>
    public bool IsNetworkRelayAvailable => OperatingSystem.IsWindows();

    private bool _isNetworkRelayEnabled;

    /// <summary>
    /// Whether LAN games join the server's network relay, launcher-wide. Changing it saves the setting
    /// and takes running games off the relay, or puts back the ones that were started on it.
    /// </summary>
    public bool IsNetworkRelayEnabled
    {
        get => _isNetworkRelayEnabled;
        set
        {
            if (!SetProperty(ref _isNetworkRelayEnabled, value))
                return;

            SaveNetworkRelaySetting(value);

            _ = ApplyNetworkRelayToRunningGamesAsync(value);
        }
    }

    // Child view models
    // Child view models
    public DownloadQueueViewModel   DownloadQueue            { get; private set; } = null!;
    public SettingsViewModel        SettingsViewModel        { get; private set; } = null!;
    public ProfileViewModel         Profile                  { get; private set; } = null!;
    public EditProfileViewModel     EditProfileViewModel     { get; private set; } = null!;
    public ChatWindowViewModel      Chat                     { get; private set; } = null!;
    public PackagingWizardViewModel PackagingWizardViewModel { get; private set; } = null!;

    /// <summary>
    /// Whether the packaging entry point is offered.
    /// </summary>
    /// <remarks>
    /// Gated on the same Administrator role the server's upload and import endpoints enforce, so
    /// the UI cannot offer something the server will refuse. Also requires a platform where
    /// packaging can actually run, and a live connection to publish to.
    /// </remarks>
    [ObservableProperty]
    private bool _canPackageGames;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadChat))]
    private int _chatUnreadCount;

    public bool HasUnreadChat => ChatUnreadCount > 0;

    // Mirrored on the taskbar button, as Discord does
    partial void OnChatUnreadCountChanged(int value) =>
        _serviceProvider.GetService<TaskbarAttentionService>()?.SetBadge(value);

    [ObservableProperty]
    private bool _isNavigating;

    public event EventHandler? LogoutRequested;

    public ShellViewModel(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _logger = serviceProvider.GetRequiredService<ILogger<ShellViewModel>>();
        _navigationService = serviceProvider.GetRequiredService<INavigationService>();

        _navigationService.PropertyChanged += OnNavigationPropertyChanged;

        if (Custom.Boot.LapisBoot.For(serviceProvider) is { } boot)
            boot.Changed += () => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(HasServer)));

        // Initialize Profile early so titlebar bindings never hit null
        Profile = new ProfileViewModel(serviceProvider);

        _isNetworkRelayEnabled = ReadNetworkRelaySetting();
    }

    private bool ReadNetworkRelaySetting()
    {
        using var scope = _serviceProvider.CreateScope();

        return scope.ServiceProvider.GetRequiredService<SettingsProvider<Settings.Settings>>().CurrentValue.NetworkRelay.Enabled;
    }

    private void SaveNetworkRelaySetting(bool enabled)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();

            scope.ServiceProvider.GetRequiredService<SettingsProvider<Settings.Settings>>()
                .Update(s => s.NetworkRelay.Enabled = enabled);

            // The Settings page may be open behind the menu; keep its checkbox from saving the old value back
            if (SettingsViewModel != null)
                SettingsViewModel.JoinNetworkRelay = enabled;

            _logger.LogInformation("Network relay turned {State} launcher-wide", enabled ? "on" : "off");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the network relay setting");
        }
    }

    /// <summary>
    /// Takes every running game off the relay, or puts back the ones that were started on it. Games
    /// started without a relay session have nothing to join and are left alone.
    /// </summary>
    private async Task ApplyNetworkRelayToRunningGamesAsync(bool enabled)
    {
        var sessions = _serviceProvider.GetService<InterposerSessionService>();

        if (sessions == null)
            return;

        foreach (var session in sessions.All.Where(s => s.JoinsRelay))
        {
            var state = session.Relay.State;

            try
            {
                if (!enabled && state is RelayState.Connected or RelayState.Connecting or RelayState.Reconnecting)
                    await session.DisconnectRelayAsync();
                else if (enabled && state is RelayState.Disabled or RelayState.Failed)
                    await session.ReconnectRelayAsync();
            }
            catch (Exception ex)
            {
                // The game may have exited or stopped answering; its page shows where it stands
                _logger.LogWarning(ex, "Could not turn the relay {State} for running game {GameId}", enabled ? "on" : "off", session.GameId);
            }
        }
    }

    private void OnSettingsSaved(object? sender, EventArgs e)
    {
        // Saved from the Settings page; reflect it without re-saving or touching running games
        if (SetProperty(ref _isNetworkRelayEnabled, ReadNetworkRelaySetting(), nameof(IsNetworkRelayEnabled)))
            _logger.LogInformation("Network relay setting changed from Settings: {Enabled}", _isNetworkRelayEnabled);
    }

    private void OnNavigationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(INavigationService.CurrentView))
            ContentView = _navigationService.CurrentView;
        else if (e.PropertyName == nameof(INavigationService.IsNavigating))
            IsNavigating = _navigationService.IsNavigating;
    }

    public void SetOfflineMode(bool offline)
    {
        IsOfflineMode = offline;
        _logger.LogInformation("Offline mode set to: {IsOffline}", offline);
    }


    public async Task InitializeAsync()
    {
        _logger.LogInformation("ShellViewModel initializing... (Offline: {IsOffline})", IsOfflineMode);

        InitializeChildren();

        var authenticationService = _serviceProvider.GetRequiredService<AuthenticationService>();

        CanPackageGames =
            PackagingWizardViewModel.Session.IsSupported &&
            !IsOfflineMode &&
            authenticationService.CanManageGames();

        Chat = new ChatWindowViewModel(_serviceProvider);

        await Chat.InitializeAsync();

        Chat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatWindowViewModel.TotalUnreadCount))
                ChatUnreadCount = Chat.TotalUnreadCount;
        };

        Chat.OpenRequested += (_, _) => OpenChatRequested?.Invoke(this, EventArgs.Empty);
        Chat.MessageReceivedWhileInactive += (_, _) => ChatMessageReceivedWhileInactive?.Invoke(this, EventArgs.Empty);

        // Listened to from the start, not just once the window is opened, so messages are
        // counted and notified while the user is elsewhere in the launcher
        if (!IsOfflineMode)
            _ = Chat.LoadThreadsAsync();

        DownloadQueue.InstallCompleted += OnInstallCompleted;
        DownloadQueue.ToolInstallCompleted += OnToolInstallCompleted;
        DownloadQueue.Initialize();

        if (!IsOfflineMode)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var authenticationClient = scope.ServiceProvider.GetRequiredService<AuthenticationClient>();
                AreUserLibrariesEnabled = await authenticationClient.GetEnableUserLibrariesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch user library setting; defaulting to enabled");
            }
        }

        _ = Profile.LoadAsync(IsOfflineMode);

        if (!IsOfflineMode)
        {
            _ = ImportInBackgroundAsync();
            _ = InstallRequiredPluginsAsync();
        }

        // The library is the home page; the depot (a server's games) only when libraries are off server-side
        if (AreUserLibrariesEnabled || !HasServer)
            ShowLibrary();
        else
            ShowDepot();

        _logger.LogInformation("ShellViewModel initialization complete");
    }

    /// <summary>The page view models, built without connecting to anything (the fixtures call this too).</summary>
    private void InitializeChildren()
    {
        DownloadQueue            = new DownloadQueueViewModel(_serviceProvider);
        SettingsViewModel        = new SettingsViewModel(_serviceProvider);
        EditProfileViewModel     = new EditProfileViewModel(_serviceProvider, Profile);
        PackagingWizardViewModel = new PackagingWizardViewModel(_serviceProvider);
        Features                 = new FeatureNavigator(_serviceProvider, _navigationService, _ => ShowSettings()) { ServerQueue = DownloadQueue };

        SettingsViewModel.SettingsSaved += OnSettingsSaved;
    }

    /// <summary>
    /// Installs the plugins the server requires that this launcher lacks. They load at the next
    /// start, so the player is told to restart when any were installed.
    /// </summary>
    private async Task InstallRequiredPluginsAsync()
    {
        try
        {
            var staged = await _serviceProvider.GetRequiredService<LauncherPluginService>().InstallRequiredAsync();

            if (staged.Count > 0)
                await Views.AlertOverlay.ShowAsync("Plugins Installed",
                    $"The server requires {string.Join(", ", staged.Select(p => p.Package.Title ?? p.Package.Id))}. Restart the launcher to start using {(staged.Count == 1 ? "it" : "them")}.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not install the plugins the server requires");
        }
    }

    private async Task ImportInBackgroundAsync()
    {
        IsImportRunning = true;

        try
        {
            await Task.Run(async () =>
            {
                using var scope = _serviceProvider.CreateScope();
                var importService = scope.ServiceProvider.GetRequiredService<ImportService>();

                // Track progress on the UI thread
                importService.OnImportStarted.EventRaised += OnImportStarted;
                importService.OnImportStatusUpdate.EventRaised += OnImportStatusUpdated;
                importService.OnImportComplete.EventRaised += OnImportCompleted;

                await importService.ImportLibraryAsync();

                // Queue updates for installed games that take them now the library knows the latest versions
                try
                {
                    await scope.ServiceProvider.GetRequiredService<AutoUpdateService>().CheckAllAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Automatic update check failed");
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Background import failed");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ImportIndex = 0;
                ImportTotal = 0;
                IsImportRunning = false;
            });
        }
    }

    private async Task OnImportStarted(ImportStatusUpdate update)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ImportIndex = 0;
            ImportTotal = update.Total;
        });
    }

    private async Task OnImportStatusUpdated(ImportStatusUpdate update)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ImportIndex = update.Index;
        });
    }

    private async Task OnImportCompleted(ImportStatusUpdate update)
    {
        // Run the heavy data loading off the UI thread
        try
        {
            await LoadViewModelsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload view models after import");
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ImportIndex = 0;
            ImportTotal = 0;
        });
    }

    /// <summary>After an import the page on screen reads what the library sync wrote.</summary>
    private async Task LoadViewModelsAsync()
    {
        if (ContentView is Features.Catalog.CatalogViewModel catalog)
            await Dispatcher.UIThread.InvokeAsync(() => catalog.LoadAsync());
    }


    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsOfflineMode || IsSyncing) return;
        _ = ImportInBackgroundAsync();
    }


    [RelayCommand]
    private async Task TryGoOnlineAsync()
    {
        if (!IsOfflineMode) return;

        IsCheckingConnection = true;

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var connectionClient = scope.ServiceProvider.GetRequiredService<IConnectionClient>();
            var authService      = scope.ServiceProvider.GetRequiredService<AuthenticationService>();

            if (await connectionClient.PingAsync())
            {
                await authService.Login();

                if (connectionClient.IsConnected())
                {
                    IsOfflineMode = false;
                    OnPropertyChanged(nameof(HasServer));
                    _ = ImportInBackgroundAsync();
                    return;
                }
            }

            _logger.LogWarning("Server still unreachable");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to go online");
        }
        finally
        {
            IsCheckingConnection = false;
        }
    }

    [RelayCommand]
    private void GoOffline()
    {
        if (IsOfflineMode)
            return;

        IsOfflineMode = true;
        OnPropertyChanged(nameof(HasServer));
    }


    [RelayCommand]
    private async Task LogoutAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        
        var authService = scope.ServiceProvider.GetRequiredService<AuthenticationService>();
        
        await authService.Logout();
        
        LogoutRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ShowDownloadQueue() => Features.OpenDownloads();

    [RelayCommand]
    private void ShowDepot() => Features.OpenDepot();

    [RelayCommand]
    private void ShowLibrary() => Features.OpenLibrary();

    [RelayCommand]
    private void ShowDiscover() => Features.OpenDiscover();

    [RelayCommand]
    private void ShowPeers() => Features.OpenPeers();

    /// <summary>Game selected from anywhere (the tray, a protocol link, an older caller): it opens the one game page.</summary>
    internal void OnGameSelected(object? sender, SDK.Models.Game game) => _ = Features.OpenGameAsync(game.Id);

    public Task NavigateToGameByIdAsync(Guid gameId) => Features.OpenGameAsync(gameId);

    /// <summary>
    /// Launches the game's primary action if it is installed. Used by the system tray
    /// "recently played" shortcuts. Does nothing (beyond logging) if the game is not
    /// installed or has no runnable action.
    /// </summary>
    public async Task RunGameByIdAsync(Guid gameId)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var gameService = scope.ServiceProvider.GetRequiredService<GameService>();

            var localGame = await gameService.GetAsync(gameId);
            
            if (localGame is not { Installed: true })
                return;

            var gameClient = scope.ServiceProvider.GetRequiredService<GameClient>();
            var actions = await gameClient.GetActionsAsync(localGame.InstallDirectory, gameId);
            var (action, cancelled) = await Views.GameActionsOverlay.ChoosePlayActionAsync(localGame.Title, actions);

            if (cancelled)
                return;

            if (action == null)
            {
                _logger.LogWarning("No runnable action for game {GameId}", gameId);
                return;
            }

            await gameService.Run(localGame, action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to run game {GameId}", gameId);
        }
    }


    private async void OnInstallCompleted(object? sender, Guid gameId) => await LoadViewModelsAsync();

    private void OnToolInstallCompleted(object? sender, Guid gameId) { }


    [RelayCommand]
    private void ShowSettings()
    {
        SettingsViewModel.Load();

        _navigationService.NavigateTo(SettingsViewModel);
    }

    /// <summary>Alias and avatar live on the server, so this is offered only while online.</summary>
    [RelayCommand]
    private async Task ShowEditProfileAsync()
    {
        if (IsOfflineMode)
            return;

        // Shown straight away; the server's say on what may change fills in as it arrives
        var load = EditProfileViewModel.LoadAsync();

        await Views.EditProfileOverlay.ShowAsync(EditProfileViewModel);

        await load;
    }

    [RelayCommand]
    private async Task ShowPackagingAsync()
    {
        if (!CanPackageGames)
            return;

        // Start from a clean package each time; a half-finished capture from a previous visit
        // would silently contaminate the next one.
        await PackagingWizardViewModel.ResetAsync();

        _navigationService.NavigateTo(PackagingWizardViewModel);
    }

    [RelayCommand]
    private async Task OpenChatAsync()
    {
        if (Chat == null)
            return;

        // Loaded at startup; this catches a launcher that started offline
        await Chat.LoadThreadsAsync();

        Chat.SelectMostRecentThread();

        // Raise event so the view layer can show the window
        OpenChatRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? OpenChatRequested;

    /// <summary>Someone else's message arrived while the chat window wasn't focused</summary>
    public event EventHandler? ChatMessageReceivedWhileInactive;
}

/// <summary>The left rail shown beside the shell's content.</summary>
public enum ShellRail
{
    None,

    /// <summary>The one rail: Library, Discover, Depot (with a server), Peers and Downloads.</summary>
    Features,
}
