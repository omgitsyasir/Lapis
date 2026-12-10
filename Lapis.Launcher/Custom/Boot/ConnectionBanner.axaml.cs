using System;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lapis.Launcher.Custom.Boot;

public partial class ConnectionBanner : UserControl
{
    private ConnectionBannerViewModel? _model;

    public ConnectionBanner()
    {
        InitializeComponent();
        IsVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (_model == null && LapisBoot.Current is { } boot)
            DataContext = _model = new ConnectionBannerViewModel(boot);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model?.Dispose();
        _model = null;
    }
}

/// <summary>The banner's text and buttons, following <see cref="LapisBoot.Changed"/>.</summary>
public sealed partial class ConnectionBannerViewModel : ObservableObject, IDisposable
{
    private readonly LapisBoot _boot;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _message = "";

    public ConnectionBannerViewModel(LapisBoot boot)
    {
        _boot = boot;
        _boot.Changed += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        IsVisible = _boot.State == LapisConnectionState.SignedOut;

        var server = _boot.ServerName is { Length: > 0 } name ? name : "the server";
        Message = _boot.SignedOutReason is { Length: > 0 } reason
            ? $"{reason} Sign in to {server} again for its games, cloud saves and achievements; your games on this computer still play."
            : $"You're not signed in to {server}. Your games on this computer still play; sign in for the server's games, cloud saves and achievements.";
    }

    [RelayCommand]
    private System.Threading.Tasks.Task SignIn() => _boot.ShowSignIn();

    [RelayCommand]
    private void ConnectServer() => _boot.ShowConnectServer();

    public void Dispose() => _boot.Changed -= Refresh;
}
