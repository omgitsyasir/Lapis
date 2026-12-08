using System;
using System.Threading.Tasks;
using Avalonia.Threading;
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
    private bool _loading;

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

    public PlayerIdentitySettingsViewModel(LapisPlayerIdentity identity)
    {
        _identity = identity;
        _loading = true;

        var (persona, steamId) = identity.GetSaved();

        PersonaName = persona;
        SteamId = steamId.Length > 0 ? steamId : LapisPlayerIdentity.DefaultSteamId;

        _loading = false;

        _ = LoadUserNameAsync();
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
