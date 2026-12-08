using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.ViewModels.Components;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>
/// The developer bridge status pill beside CLOUD STATUS: <c>Bridge: NamedPipe (Ready)</c>,
/// <c>Bridge: FileWatch (Watching)</c>, <c>Bridge: FileWatch (Path not found)</c>. Shown only while
/// Developer Options are on and the game is installed. Looks again every few seconds, since a watched
/// file can appear at any time.
/// </summary>
public sealed partial class BridgeStatusPillViewModel : ObservableObject, IDisposable
{
    private readonly GameActionBarViewModel _actionBar;
    private readonly BridgeScanner _scanner;
    private readonly BridgeRuntime? _runtime;
    private readonly LapisDeveloperOptions _options;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(5) };
    private int _version;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private string _text = "Bridge: ...";

    [ObservableProperty]
    private bool _isProblem;

    public BridgeStatusPillViewModel(GameActionBarViewModel actionBar, BridgeScanner scanner, BridgeRuntime? runtime, LapisDeveloperOptions options)
    {
        _actionBar = actionBar;
        _scanner = scanner;
        _runtime = runtime;
        _options = options;

        _actionBar.PropertyChanged += OnActionBarChanged;
        _options.PropertyChanged += OnOptionsChanged;

        if (_runtime != null)
            _runtime.RunsChanged += OnRunsChanged;

        _poll.Tick += (_, _) => _ = RefreshAsync();

        _ = RefreshAsync();
    }

    private void OnActionBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameActionBarViewModel.GameId) or nameof(GameActionBarViewModel.IsInstalled)
            or nameof(GameActionBarViewModel.IsRunning) or nameof(GameActionBarViewModel.InstallDirectory))
            _ = RefreshAsync();
    }

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LapisDeveloperOptions.Enabled))
            Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    private void OnRunsChanged(Guid gameId)
    {
        if (gameId == _actionBar.GameId)
            Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        var version = ++_version;
        var visible = _options.Enabled && _actionBar.IsInstalled && _actionBar.GameId != Guid.Empty;

        IsVisible = visible;
        _poll.IsEnabled = visible;

        if (!visible)
            return;

        try
        {
            var status = await _scanner.GetStatusAsync(_actionBar.GameId, _actionBar.InstallDirectory);

            if (version != _version)
                return;

            Text = status.Text;
            IsProblem = status.IsProblem;
        }
        catch (Exception ex)
        {
            if (version == _version)
            {
                Text = "Bridge: Error";
                IsProblem = true;
            }

            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    public void Dispose()
    {
        _version++;
        _poll.Stop();
        _actionBar.PropertyChanged -= OnActionBarChanged;
        _options.PropertyChanged -= OnOptionsChanged;

        if (_runtime != null)
            _runtime.RunsChanged -= OnRunsChanged;
    }
}
