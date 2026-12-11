using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Core.Presence;
using Lapis.Launcher.Custom.Drivers;
using Lapis.Launcher.Custom.Transfers;
using Lapis.Launcher.Drivers.Gbe;

namespace Lapis.Launcher.Features.Settings;

// ----- P2P Mesh & Peers -----

public sealed partial class PeerRowViewModel(PeerInfo peer, P2PSettingsViewModel owner) : ObservableObject
{
    public string PeerId { get; } = peer.PeerId;

    public string Name { get; } = peer.Name;

    public bool Online { get; } = peer.Online;

    public string OnlineText => Online ? "online" : "offline";

    [ObservableProperty]
    private PeerRole _role = peer.Role;

    public static PeerRole[] Roles { get; } = [PeerRole.Restricted, PeerRole.Full, PeerRole.Admin];

    partial void OnRoleChanged(PeerRole value) => owner.RoleChanged(this, value);
}

/// <summary>
/// Settings → P2P Mesh &amp; Peers: this device's id, the paired devices with their roles, and pairing by invite link.
/// Only <see cref="IP2PService"/>; without <c>lapis-p2p</c> the card says so and the rest stays quiet.
/// </summary>
public sealed partial class P2PSettingsViewModel : ObservableObject, IDisposable
{
    private readonly IP2PService? _p2p;
    private bool _loading;

    public P2PSettingsViewModel(IP2PService? p2p)
    {
        _p2p = p2p;

        if (_p2p != null)
        {
            _p2p.PeersChanged += OnChanged;
            _p2p.StatusChanged += OnChanged;
        }
    }

    public ObservableCollection<PeerRowViewModel> Peers { get; } = [];

    public static PeerRole[] Roles { get; } = [PeerRole.Restricted, PeerRole.Full, PeerRole.Admin];

    public bool IsRunning => _p2p is { Status: P2PStatus.Running };

    public string StatusText => _p2p?.Status switch
    {
        P2PStatus.Running => "Running",
        P2PStatus.Starting => "Starting…",
        P2PStatus.Incompatible => "The lapis-p2p next to the launcher isn't the version Lapis expects (v0.1.0).",
        P2PStatus.Failed => "lapis-p2p stopped. Lapis restarts it; the log says why.",
        _ => "Not installed. Put lapis-p2p v0.1.0 beside the launcher to share games with paired devices.",
    };

    public string DeviceId => _p2p?.DeviceId ?? "";

    public bool HasDeviceId => !string.IsNullOrEmpty(DeviceId);

    [ObservableProperty]
    private PeerRole _inviteRole = PeerRole.Restricted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInvite))]
    private string? _inviteLink;

    public bool HasInvite => !string.IsNullOrEmpty(InviteLink);

    [ObservableProperty]
    private string _acceptLink = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? _message;

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public async Task LoadAsync()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DeviceId));
        OnPropertyChanged(nameof(HasDeviceId));

        _loading = true;

        try
        {
            Peers.Clear();

            if (_p2p is { Status: P2PStatus.Running })
                foreach (var peer in await _p2p.ListPeersAsync())
                    Peers.Add(new PeerRowViewModel(peer, this));
        }
        catch (Exception ex)
        {
            Message = $"The peers couldn't be listed: {ex.Message}";
        }
        finally
        {
            _loading = false;
        }
    }

    internal async void RoleChanged(PeerRowViewModel row, PeerRole role)
    {
        if (_loading || _p2p == null)
            return;

        // Roles are enforced by lapis-p2p; the launcher only asks, and shows what it said
        var ok = await _p2p.SetRoleAsync(row.PeerId, role);
        Message = ok ? $"{row.Name} is now {role}." : $"{row.Name}'s role couldn't be changed.";
        await LoadAsync();
    }

    [RelayCommand]
    private async Task CreateInvite()
    {
        InviteLink = _p2p == null ? null : await _p2p.CreatePairingLinkAsync(InviteRole);
        Message = HasInvite ? "Give this link to the other device. It works once." : "An invite couldn't be made.";
    }

    [RelayCommand]
    private async Task Accept()
    {
        if (_p2p == null || string.IsNullOrWhiteSpace(AcceptLink))
            return;

        var peer = await _p2p.AcceptPairingAsync(AcceptLink.Trim());
        Message = peer == null ? "That link didn't pair. Check it and try again." : $"Paired with {peer.Name}.";
        AcceptLink = "";
        await LoadAsync();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = LoadAsync());

    public void Dispose()
    {
        if (_p2p == null)
            return;

        _p2p.PeersChanged -= OnChanged;
        _p2p.StatusChanged -= OnChanged;
    }
}

// ----- Sources & Extensions: the Extension Store -----

public sealed partial class ExtensionRowViewModel(ExtensionStoreViewModel owner, ExtensionManifest manifest, string origin, string sourceKey, string state, bool canInstall, bool canApprove = false, bool canUninstall = false, bool enabled = false) : ObservableObject
{
    public ExtensionManifest Manifest { get; } = manifest;

    public string SourceKey { get; } = sourceKey;

    public string Title => string.IsNullOrWhiteSpace(Manifest.DisplayName) ? Manifest.Id : Manifest.DisplayName;

    public string Detail => $"{Manifest.Id} · v{Manifest.Version} · {Manifest.Kind} · {origin}" + (Manifest.IsExecutable ? " · runs code" : " · data only");

    public string State { get; } = state;

    public bool CanInstall { get; } = canInstall;

    public bool CanApprove { get; } = canApprove;

    public bool CanUninstall { get; } = canUninstall;

    public bool Enabled { get; } = enabled;

    [RelayCommand]
    private Task Install() => owner.InstallAsync(this);

    [RelayCommand]
    private Task Approve() => owner.ApproveAsync(this);

    [RelayCommand]
    private Task Reject() => owner.RejectAsync(this);

    [RelayCommand]
    private Task Uninstall() => owner.UninstallAsync(this);

    [RelayCommand]
    private Task Toggle() => owner.ToggleAsync(this);
}

/// <summary>
/// The Extension Store: what the server, paired devices and local folders offer, what's installed, and what waits
/// for the player's approval. Data packages install on their hashes; anything that runs code needs a trusted
/// publisher's signature and the player's approval of that exact version, shown here before it runs.
/// </summary>
public sealed partial class ExtensionStoreViewModel(ExtensionManager? manager) : ObservableObject
{
    public ObservableCollection<ExtensionRowViewModel> Available { get; } = [];

    public ObservableCollection<ExtensionRowViewModel> Pending { get; } = [];

    public ObservableCollection<ExtensionRowViewModel> Installed { get; } = [];

    public bool IsAvailable => manager != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? _message;

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    [ObservableProperty]
    private bool _isBusy;

    public async Task LoadAsync()
    {
        Available.Clear();
        Pending.Clear();
        Installed.Clear();

        if (manager == null)
            return;

        IsBusy = true;

        try
        {
            var installed = await manager.ListInstalledAsync();

            foreach (var extension in installed)
                Installed.Add(new ExtensionRowViewModel(this, new ExtensionManifest(extension.Id, extension.Version, extension.Kind, extension.DisplayName, [], [], [], extension.PublisherKey),
                    extension.SourceKey, extension.SourceKey, extension.Enabled ? "ENABLED" : "DISABLED", false, canUninstall: true, enabled: extension.Enabled));

            foreach (var pending in manager.Pending())
                Pending.Add(new ExtensionRowViewModel(this, pending.Manifest, pending.SourceKey, pending.SourceKey, "WAITING FOR YOUR APPROVAL", false, canApprove: true));

            foreach (var item in await manager.ListAvailableAsync())
            {
                if (installed.Any(i => i.Id == item.Manifest.Id && i.Version == item.Manifest.Version))
                    continue;

                Available.Add(new ExtensionRowViewModel(this, item.Manifest, $"{item.SourceName} ({item.Origin})", item.SourceKey, item.Manifest.IsExecutable ? "SIGNED CODE" : "DATA", true));
            }
        }
        catch (Exception ex)
        {
            Message = $"The store couldn't be read: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    internal async Task InstallAsync(ExtensionRowViewModel row)
    {
        if (manager == null)
            return;

        var result = await manager.InstallAsync(row.SourceKey, row.Manifest);
        Message = result.Outcome switch
        {
            InstallOutcome.Installed => $"{row.Title} installed.",
            InstallOutcome.NeedsApproval => $"{row.Title} is signed by a trusted publisher. Approve this version to let it run.",
            _ => $"{row.Title} wasn't installed: {result.Reason}",
        };
        await LoadAsync();
    }

    internal async Task ApproveAsync(ExtensionRowViewModel row)
    {
        if (manager == null)
            return;

        var result = await manager.ApproveAsync(row.Manifest.Id, row.Manifest.Version);
        Message = result.Outcome == InstallOutcome.Installed ? $"{row.Title} v{row.Manifest.Version} approved." : $"{row.Title} wasn't approved: {result.Reason}";
        await LoadAsync();
    }

    internal async Task RejectAsync(ExtensionRowViewModel row)
    {
        if (manager != null)
            await manager.RejectPendingAsync(row.Manifest.Id, row.Manifest.Version);

        await LoadAsync();
    }

    internal async Task UninstallAsync(ExtensionRowViewModel row)
    {
        if (manager == null)
            return;

        Message = await manager.UninstallAsync(row.Manifest.Id) ? $"{row.Title} removed." : $"{row.Title} couldn't be removed.";
        await LoadAsync();
    }

    internal async Task ToggleAsync(ExtensionRowViewModel row)
    {
        if (manager == null)
            return;

        var result = await manager.SetEnabledAsync(row.Manifest.Id, !row.Enabled);
        Message = result.Outcome == InstallOutcome.Installed ? $"{row.Title} {(row.Enabled ? "disabled" : "enabled")}." : $"{row.Title}: {result.Reason}";
        await LoadAsync();
    }
}

// ----- Social & Diagnostics: Discord -----

/// <summary>Discord Rich Presence on or off, the application id and how much it shows, saved at once.</summary>
public sealed partial class SocialSettingsViewModel : ObservableObject
{
    private readonly LapisSocialSettings? _settings;
    private bool _loading;

    public SocialSettingsViewModel(LapisSocialSettings? settings)
    {
        _settings = settings;
        _loading = true;
        var values = settings?.Current ?? new LapisSocialSettings.Values();
        DiscordEnabled = values.DiscordEnabled;
        ClientId = values.DiscordClientId;
        Privacy = values.Privacy;
        _loading = false;
    }

    public static PresencePrivacy[] Levels { get; } = [PresencePrivacy.Off, PresencePrivacy.GameNameOnly, PresencePrivacy.FullDetailsWithCoop];

    public bool IsAvailable => _settings != null;

    [ObservableProperty]
    private bool _discordEnabled;

    [ObservableProperty]
    private string _clientId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrivacyText))]
    private PresencePrivacy _privacy;

    public string PrivacyText => Privacy switch
    {
        PresencePrivacy.Off => "Discord shows nothing about what you play.",
        PresencePrivacy.GameNameOnly => "Discord shows the game's title and nothing else.",
        _ => "Discord shows the title, what the game reports, and the size of your co-op party.",
    };

    partial void OnDiscordEnabledChanged(bool value) => Save();

    partial void OnClientIdChanged(string value) => Save();

    partial void OnPrivacyChanged(PresencePrivacy value) => Save();

    private void Save()
    {
        if (!_loading)
            _settings?.Save(new LapisSocialSettings.Values(DiscordEnabled, ClientId.Trim(), Privacy));
    }
}

// ----- Lapis GBE & Overlays -----

/// <summary>The default overlay, whether it's applied on its own, and whether Lapis GBE's files are present.</summary>
public sealed partial class GbeSettingsViewModel : ObservableObject
{
    private readonly LapisOverlayPreferences? _preferences;
    private readonly IGbeBinarySource? _binaries;
    private bool _loading;

    public GbeSettingsViewModel(LapisOverlayPreferences? preferences, IGbeBinarySource? binaries)
    {
        _preferences = preferences;
        _binaries = binaries;
        _loading = true;
        UseGbe = preferences?.DefaultProvider == LapisGbeOverlayProvider.ProviderKey;
        AutoApply = preferences?.AutoApply ?? true;
        _loading = false;
    }

    public bool IsAvailable => _preferences != null;

    [ObservableProperty]
    private bool _useGbe;

    [ObservableProperty]
    private bool _autoApply;

    public string BinariesText
    {
        get
        {
            var found = _binaries?.Find();

            if (found == null || !found.Any)
                return "Lapis GBE's files aren't installed. Games that use the Steam API stay on Needs setup until they are, and play with Play without overlay.";

            var parts = new[] { found.Windows32 != null ? "Windows 32-bit" : null, found.Windows64 != null ? "Windows 64-bit" : null, found.Linux64 != null ? "Linux 64-bit" : null }.Where(p => p != null);
            return $"Installed for {string.Join(", ", parts)}" + (string.IsNullOrEmpty(found.Version) ? "." : $" (version {found.Version}).");
        }
    }

    public string Guard => "Games with Denuvo, VMProtect, Arxan or a kernel anti-cheat (EasyAntiCheat, BattlEye, Vanguard and the like) never get an overlay, whatever is set here.";

    partial void OnUseGbeChanged(bool value) => Save();

    partial void OnAutoApplyChanged(bool value) => Save();

    private void Save()
    {
        if (!_loading)
            _preferences?.Save(UseGbe ? LapisGbeOverlayProvider.ProviderKey : null, AutoApply);
    }
}
