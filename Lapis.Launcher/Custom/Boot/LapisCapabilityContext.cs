using System;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Connectivity;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Custom.Saves.Sync;
using Lapis.Launcher.Services.Catalog;

namespace Lapis.Launcher.Custom.Boot;

/// <summary>
/// What's reachable now, for <see cref="GameCapabilities"/>: the active server's key and <see cref="LapisBoot"/>'s
/// connection state (no server is Local, never "offline"), and whether Save Backups are on.
/// </summary>
public sealed class LapisCapabilityContext : ICapabilityContextSource, IDisposable
{
    private readonly LapisBoot? _boot;
    private readonly IServerKeySource _serverKey;
    private readonly LocalSaveFolderSettings? _saveFolder;
    private readonly IP2PService? _p2p;

    public LapisCapabilityContext(IServerKeySource serverKey, LapisBoot? boot = null, LocalSaveFolderSettings? saveFolder = null, IP2PService? p2p = null)
    {
        _p2p = p2p;
        _serverKey = serverKey;
        _boot = boot;
        _saveFolder = saveFolder;

        if (_boot != null)
            _boot.Changed += OnBootChanged;

        if (_p2p != null)
            _p2p.StatusChanged += OnP2PChanged;
    }

    public CapabilityContext Current => For(_serverKey.Current, _boot?.State ?? LapisConnectionState.None, SaveBackupsOn(), _p2p is { Status: P2PStatus.Running });

    public event EventHandler? Changed;

    /// <summary>The context for a server key and connection state (pure).</summary>
    public static CapabilityContext For(string? serverKey, LapisConnectionState state, bool localSaveBackups = true, bool p2pAvailable = false)
    {
        var key = string.IsNullOrWhiteSpace(serverKey) || state == LapisConnectionState.None ? null : serverKey;

        return new CapabilityContext(
            ConnectivityState.From(key, reachable: state is LapisConnectionState.Online or LapisConnectionState.SignedOut, signedIn: state == LapisConnectionState.Online),
            localSaveBackups,
            p2pAvailable);
    }

    private bool SaveBackupsOn()
    {
        try
        {
            return _saveFolder?.Current.Enabled ?? true;
        }
        catch
        {
            return true;
        }
    }

    private void OnBootChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private void OnP2PChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_boot != null)
            _boot.Changed -= OnBootChanged;

        if (_p2p != null)
            _p2p.StatusChanged -= OnP2PChanged;
    }
}
