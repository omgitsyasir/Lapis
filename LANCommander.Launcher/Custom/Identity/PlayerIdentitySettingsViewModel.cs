using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using LANCommander.Custom.Contracts.Devices;
using LANCommander.Launcher.Custom.Devices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LANCommander.Launcher.Custom.Identity;

/// <summary>
/// Settings → Player Identity. Saves as you type: the persona name always, the SteamID64 once it's valid
/// (an invalid one shows why and isn't saved).
/// </summary>
public sealed partial class PlayerIdentitySettingsViewModel : ObservableObject
{
    private readonly LapisPlayerIdentity _identity;
    private readonly LapisDevice? _device;
    private readonly LapisDeviceService? _devices;
    private CancellationTokenSource? _renameDelay;
    private bool _loading;

    /// <summary>This computer's name on the server; empty is the machine name.</summary>
    [ObservableProperty]
    private string _deviceName = "";

    [ObservableProperty]
    private string _deviceId = "";

    [ObservableProperty]
    private string _deviceStatus = "";

    /// <summary>The user's other devices on the server, for "Link existing server device".</summary>
    public ObservableCollection<DeviceChoice> OtherDevices { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkDeviceCommand))]
    private DeviceChoice? _selectedDevice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherDevices))]
    private bool _devicesLoaded;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkDeviceCommand))]
    private bool _linking;

    /// <summary>Two clicks link: the first arms the button, the second links.</summary>
    [ObservableProperty]
    private bool _confirmLink;

    public bool HasDevice => _device != null;

    public bool HasOtherDevices => DevicesLoaded && OtherDevices.Count > 0;

    public string DefaultDeviceName => LapisDevice.DefaultName;

    /// <summary>Empty follows the signed-in user's name, shown as the watermark.</summary>
    [ObservableProperty]
    private string _personaName = "";

    [ObservableProperty]
    private string _personaWatermark = "Your Lapis user name";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetSteamIdCommand))]
    private string _steamId = LapisPlayerIdentity.DefaultSteamId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSteamIdError))]
    private string? _steamIdError;

    [ObservableProperty]
    private string _statusMessage = "";

    public bool HasSteamIdError => !string.IsNullOrEmpty(SteamIdError);

    public string DefaultSteamId => LapisPlayerIdentity.DefaultSteamId;

    public PlayerIdentitySettingsViewModel(LapisPlayerIdentity identity, LapisDevice? device = null, LapisDeviceService? devices = null)
    {
        _identity = identity;
        _device = device;
        _devices = devices;
        _loading = true;

        if (device != null)
        {
            DeviceName = device.Name == LapisDevice.DefaultName ? "" : device.Name;
            DeviceId = device.DeviceId.ToString();
        }

        var (persona, steamId) = identity.GetSaved();

        PersonaName = persona;
        SteamId = steamId.Length > 0 ? steamId : LapisPlayerIdentity.DefaultSteamId;

        _loading = false;

        _ = LoadUserNameAsync();
        _ = LoadDevicesAsync();
    }

    private async Task LoadDevicesAsync()
    {
        if (_device == null || _devices == null)
            return;

        try
        {
            if (!_devices.IsAvailable)
            {
                Dispatcher.UIThread.Post(() => DeviceStatus = "Connect to a Lapis server to see your other devices.");
                return;
            }

            // Make sure the server knows this device (and has its current name) before listing
            await _devices.RegisterAsync();
            var list = await _devices.ListAsync();
            var current = _device.DeviceId;

            Dispatcher.UIThread.Post(() =>
            {
                DeviceId = _device.DeviceId.ToString();

                _loading = true;
                DeviceName = _device.Name == LapisDevice.DefaultName ? "" : _device.Name;
                _loading = false;

                OtherDevices.Clear();

                foreach (var other in list.Where(d => d.DeviceId != current))
                    OtherDevices.Add(new DeviceChoice(other));

                SelectedDevice = null;
                DevicesLoaded = true;
                OnPropertyChanged(nameof(HasOtherDevices));
            });
        }
        catch
        {
            // The picker stays empty
        }
    }

    partial void OnDeviceNameChanged(string value)
    {
        if (_loading || _device == null)
            return;

        // Saved here at once; sent to the server once typing pauses
        _renameDelay?.Cancel();
        var delay = _renameDelay = new CancellationTokenSource();

        _device.SetName(value);
        DeviceStatus = "Saved.";

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(800, delay.Token);

                if (_devices == null || !_devices.IsAvailable)
                {
                    Dispatcher.UIThread.Post(() => DeviceStatus = "Saved. The server gets the new name when you're next connected.");
                    return;
                }

                var sent = await _devices.RenameAsync(value, delay.Token);

                if (!delay.IsCancellationRequested)
                    Dispatcher.UIThread.Post(() => DeviceStatus = sent ? "Saved, on this computer and the server." : "Saved here; the server will get it later.");
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    partial void OnSelectedDeviceChanged(DeviceChoice? value) => ConfirmLink = false;

    private bool CanLinkDevice() => SelectedDevice != null && !Linking;

    [RelayCommand(CanExecute = nameof(CanLinkDevice))]
    private async Task LinkDeviceAsync()
    {
        if (SelectedDevice is not { } choice || _devices == null || _device == null)
            return;

        if (!ConfirmLink)
        {
            ConfirmLink = true;
            DeviceStatus = $"Click Link again to make this launcher \"{choice.Name}\". This device's saves and sessions move to it.";
            return;
        }

        Linking = true;
        ConfirmLink = false;

        try
        {
            var linked = await _devices.LinkAsync(choice.Info.DeviceId);

            if (linked == null)
            {
                DeviceStatus = "Couldn't link to that device.";
                return;
            }

            DeviceStatus = $"This launcher is now \"{linked.Name}\".";
            await LoadDevicesAsync();
        }
        finally
        {
            Linking = false;
        }
    }

    private async Task LoadUserNameAsync()
    {
        try
        {
            var name = await _identity.GetUserNameAsync();

            if (!string.IsNullOrWhiteSpace(name))
                Dispatcher.UIThread.Post(() => PersonaWatermark = $"{name} (your Lapis user name)");
        }
        catch
        {
            // The watermark keeps its generic text
        }
    }

    partial void OnPersonaNameChanged(string value) => Save();

    partial void OnSteamIdChanged(string value)
    {
        SteamIdError = LapisPlayerIdentity.ValidateSteamId(value);
        Save();
    }

    private bool CanResetSteamId() => SteamId?.Trim() != LapisPlayerIdentity.DefaultSteamId;

    [RelayCommand(CanExecute = nameof(CanResetSteamId))]
    private void ResetSteamId() => SteamId = LapisPlayerIdentity.DefaultSteamId;

    private void Save()
    {
        if (_loading)
            return;

        // An invalid SteamID64 isn't saved; the last valid one stays in use
        if (HasSteamIdError)
        {
            StatusMessage = "";
            return;
        }

        try
        {
            _identity.Save(PersonaName, SteamId);
            StatusMessage = "Saved. Games get it the next time they start.";
        }
        catch (Exception ex)
        {
            StatusMessage = "Couldn't save: " + ex.Message;
        }
    }
}

/// <summary>A server device in the link picker.</summary>
public sealed class DeviceChoice(ClientDeviceInfo info)
{
    public ClientDeviceInfo Info { get; } = info;

    public string Name => Info.Name;

    public string Detail
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>();

            if (!string.IsNullOrWhiteSpace(Info.Os))
                parts.Add(Info.Os!);

            parts.Add(Info.SaveCount == 1 ? "1 save" : $"{Info.SaveCount} saves");
            parts.Add("last seen " + Info.LastSeen.ToLocalTime().ToString("g"));

            return string.Join(" · ", parts);
        }
    }

    public override string ToString() => Name;
}
