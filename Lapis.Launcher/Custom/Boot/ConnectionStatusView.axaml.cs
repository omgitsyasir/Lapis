using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom.Servers;
using Lapis.Launcher.ViewModels;
using Lapis.Launcher.Core.P2P;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Boot;

/// <summary>What the status chrome says about the launcher's server.</summary>
public enum ConnectionStatusKind
{
    /// <summary>No server added: playing from this computer. Normal, never a warning.</summary>
    Local,

    /// <summary>No server, but paired peers are online: <c>P2P · N peers</c>. Calm and neutral, like Local.</summary>
    Peers,

    /// <summary>Signed in to a reachable server.</summary>
    Connected,

    /// <summary>A server is added but there's no valid sign-in.</summary>
    SignedOut,

    /// <summary>A server is added and can't be reached, or the player went offline: the only warning.</summary>
    ServerOffline,
}

public static class ConnectionStatusRules
{
    /// <summary>
    /// The status for <paramref name="state"/>: <see cref="ConnectionStatusKind.Local"/> whenever no server is added
    /// (upstream calls that offline mode; Lapis doesn't), else what the shell's own offline flag says, so the
    /// player's own "Switch to Offline Mode" shows as Server Offline too.
    /// </summary>
    public static ConnectionStatusKind Classify(LapisConnectionState state, bool hasServer, bool shellOffline, int onlinePeers = 0)
        => !hasServer ? (onlinePeers > 0 ? ConnectionStatusKind.Peers : ConnectionStatusKind.Local)
            : state == LapisConnectionState.SignedOut ? ConnectionStatusKind.SignedOut
            : !shellOffline ? ConnectionStatusKind.Connected
            : ConnectionStatusKind.ServerOffline;

    public static string Label(ConnectionStatusKind kind, int onlinePeers = 0) => kind switch
    {
        ConnectionStatusKind.Local => "Local",
        ConnectionStatusKind.Peers => onlinePeers == 1 ? "P2P · 1 peer" : $"P2P · {onlinePeers} peers",
        ConnectionStatusKind.Connected => "Server Connected",
        ConnectionStatusKind.SignedOut => "Signed Out",
        _ => "Server Offline",
    };
}

/// <summary>
/// The launcher's server status, in the title bar (a pill) and the footer (<see cref="Compact"/>: an icon). Replaces
/// upstream's Offline Mode pill and cloud icon, which the <c>ShowsUpstreamConnection</c> hooks hide while Lapis runs;
/// with no Lapis services (the fixtures) this is hidden and upstream's stay.
/// </summary>
public partial class ConnectionStatusView : UserControl
{
    public static readonly StyledProperty<bool> CompactProperty = AvaloniaProperty.Register<ConnectionStatusView, bool>(nameof(Compact));

    private ConnectionStatusViewModel? _model;

    public ConnectionStatusView()
    {
        InitializeComponent();
        IsVisible = false;
    }

    /// <summary>Icon only, for the footer.</summary>
    public bool Compact
    {
        get => GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (_model != null || App.Services is not { } services || LapisBoot.For(services) is not { } boot
            || services.GetService<MainWindowViewModel>() is not { } main)
            return;

        DataContext = _model = new ConnectionStatusViewModel(boot, main.ShellViewModel, services);
        IsVisible = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model?.Dispose();
        _model = null;
    }
}

/// <summary>Follows <see cref="LapisBoot.Changed"/> and the shell's offline, checking and syncing flags.</summary>
public sealed partial class ConnectionStatusViewModel : ObservableObject, IDisposable
{
    private readonly LapisBoot _boot;
    private readonly ShellViewModel _shell;
    private readonly IServiceProvider _services;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(IsLocal), nameof(IsPeers), nameof(IsConnected), nameof(IsSignedOut), nameof(IsServerOffline), nameof(ToolTip))]
    private ConnectionStatusKind _kind;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(ToolTip))]
    private int _onlinePeers;

    [ObservableProperty]
    private bool _isChecking;

    [ObservableProperty]
    private bool _isSyncing;

    public ConnectionStatusViewModel(LapisBoot boot, ShellViewModel shell, IServiceProvider services)
    {
        _boot = boot;
        _shell = shell;
        _services = services;

        _boot.Changed += Refresh;
        _shell.PropertyChanged += OnShellChanged;

        _p2p = services.GetService<IP2PService>();

        if (_p2p != null)
        {
            _p2p.PeersChanged += OnPeersChanged;
            _p2p.StatusChanged += OnPeersChanged;
            _ = CountPeersAsync();
        }

        Refresh();
    }

    private readonly IP2PService? _p2p;

    private void OnPeersChanged(object? sender, EventArgs e) => _ = CountPeersAsync();

    /// <summary>Peers online right now (none when the sidecar isn't running).</summary>
    private async Task CountPeersAsync()
    {
        try
        {
            var count = _p2p is { Status: P2PStatus.Running } ? (await _p2p.ListPeersAsync()).Count(p => p.Online) : 0;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                OnlinePeers = count;
                Refresh();
            });
        }
        catch (Exception)
        {
            // Peers are a bonus: never a failure
        }
    }

    public string Label => ConnectionStatusRules.Label(Kind, OnlinePeers);

    public bool IsPeers => Kind == ConnectionStatusKind.Peers;

    public bool IsLocal => Kind == ConnectionStatusKind.Local;

    public bool IsConnected => Kind == ConnectionStatusKind.Connected;

    public bool IsSignedOut => Kind == ConnectionStatusKind.SignedOut;

    public bool IsServerOffline => Kind == ConnectionStatusKind.ServerOffline;

    public string ToolTip
    {
        get
        {
            var server = _boot.ServerName is { Length: > 0 } name ? name : "the server";

            return Kind switch
            {
                ConnectionStatusKind.Local => "Playing from this computer. Add a Lapis Server in Settings → Servers for its games and cloud saves.",
                ConnectionStatusKind.Peers => $"{OnlinePeers} paired {(OnlinePeers == 1 ? "device is" : "devices are")} online. Click to open P2P Mesh & Peers.",
                ConnectionStatusKind.Connected => $"Connected to {server}. Click to refresh its games.",
                ConnectionStatusKind.SignedOut => $"Not signed in to {server}. Click to sign in.",
                _ => $"{server} can't be reached. Your games on this computer still play. Click to reconnect.",
            };
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.IsOfflineMode) or nameof(ShellViewModel.IsCheckingConnection) or nameof(ShellViewModel.IsSyncing) or "IsImportRunning")
            Refresh();
    }

    private void Refresh()
    {
        Kind = ConnectionStatusRules.Classify(_boot.State, ServerProfileService.ActiveAddressOf(_services) != null, _shell.IsOfflineMode, OnlinePeers);
        IsChecking = _shell.IsCheckingConnection;
        IsSyncing = _shell.IsSyncing;
        OnPropertyChanged(nameof(ToolTip));
    }

    /// <summary>The status's one action: settings for Local, refresh when connected, sign in, or reconnect.</summary>
    [RelayCommand]
    private async Task Act()
    {
        switch (Kind)
        {
            case ConnectionStatusKind.Local:
            case ConnectionStatusKind.Peers:
                if (_shell.ShowSettingsCommand.CanExecute(null))
                    _shell.ShowSettingsCommand.Execute(null);
                break;

            case ConnectionStatusKind.Connected:
                if (_shell.RefreshCommand.CanExecute(null))
                    await _shell.RefreshCommand.ExecuteAsync(null);
                break;

            case ConnectionStatusKind.SignedOut:
                await _boot.ShowSignIn();
                break;

            default:
                if (_shell.CanGoOnline)
                {
                    await _shell.TryGoOnlineCommand.ExecuteAsync(null);

                    if (!_shell.IsOfflineMode)
                        _boot.SetState(LapisConnectionState.Online, null);
                }

                break;
        }

        Refresh();
    }

    public void Dispose()
    {
        _boot.Changed -= Refresh;
        _shell.PropertyChanged -= OnShellChanged;

        if (_p2p != null)
        {
            _p2p.PeersChanged -= OnPeersChanged;
            _p2p.StatusChanged -= OnPeersChanged;
        }
    }
}
