using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom.Boot;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Servers;

public partial class ServerSettingsView : UserControl
{
    public ServerSettingsView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>Settings → Servers, first after Player Identity.</summary>
public sealed class ServerSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Servers";

    public int Order => -9;

    public Control BuildContent() => new ServerSettingsView
    {
        DataContext = new ServerSettingsViewModel(services.GetRequiredService<ServerProfileService>(), services.GetService<LapisBoot>()),
    };
}

/// <summary>The servers card: rows for each profile and one add/edit form. Changes are saved on Save.</summary>
public sealed partial class ServerSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ServerProfileService _profiles;
    private readonly LapisBoot? _boot;
    private ServerProfile? _editing;

    public ObservableCollection<ServerRowViewModel> Servers { get; } = new();

    public ObservableCollection<ProxyHeaderRowViewModel> EditHeaders { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorTitle))]
    private bool _isEditing;

    [ObservableProperty]
    private string? _editAddress;

    [ObservableProperty]
    private string? _editName;

    [ObservableProperty]
    private string? _editError;

    [ObservableProperty]
    private string? _statusMessage;

    public ServerSettingsViewModel(ServerProfileService profiles, LapisBoot? boot)
    {
        _profiles = profiles;
        _boot = boot;
        _profiles.ActiveChanged += OnActiveChanged;
        Reload();
    }

    public bool HasServers => Servers.Count > 0;

    public string EditorTitle => _editing == null ? "Add a server" : $"Edit {RowName(_editing)}";

    public void Reload()
    {
        var active = _profiles.Active?.Id;

        Servers.Clear();

        foreach (var profile in _profiles.Profiles.OrderByDescending(p => p.Id == active).ThenBy(RowName, StringComparer.CurrentCultureIgnoreCase))
            Servers.Add(new ServerRowViewModel(this, profile, profile.Id == active));

        OnPropertyChanged(nameof(HasServers));
    }

    [RelayCommand]
    private void Add() => OpenEditor(null);

    [RelayCommand]
    private void AddHeader() => EditHeaders.Add(new ProxyHeaderRowViewModel(this, null));

    [RelayCommand]
    private void Cancel()
    {
        IsEditing = false;
        _editing = null;
        EditError = null;
    }

    [RelayCommand]
    private void Save() => TrySave();

    /// <summary>Validates and saves the form; true when saved.</summary>
    public bool TrySave()
    {
        EditError = null;

        if (ServerProfiles.Normalize(EditAddress) is not { } address)
        {
            EditError = "Enter the server's address, such as https://lapis.example.com.";
            return false;
        }

        if (_profiles.Profiles.FirstOrDefault(p => p.Serves(address) && p.Id != _editing?.Id) is { } other)
        {
            EditError = $"{RowName(other)} already has that address.";
            return false;
        }

        var headers = new List<ServerProxyHeader>();

        foreach (var row in EditHeaders)
        {
            if (string.IsNullOrWhiteSpace(row.Name) && string.IsNullOrEmpty(row.Value))
                continue;

            var header = row.ToHeader();

            if (header.Problem() is { } problem)
            {
                EditError = problem;
                return false;
            }

            if (headers.Any(h => string.Equals(h.Name, header.Name, StringComparison.OrdinalIgnoreCase)))
            {
                EditError = $"'{header.Name}' is listed twice.";
                return false;
            }

            headers.Add(header);
        }

        var name = EditName?.Trim() ?? "";

        if (_editing == null)
            _profiles.Add(address, name, headers);
        else
            _profiles.Update(_editing with { BaseUrl = address, DisplayName = name, ProxyHeaders = headers });

        StatusMessage = _editing == null ? $"Added {(name.Length > 0 ? name : address.Host)}." : "Saved.";
        Cancel();
        Reload();
        return true;
    }

    internal void OpenEditor(ServerProfile? profile)
    {
        _editing = profile;
        EditAddress = profile?.BaseUrl.ToString() ?? "";
        EditName = profile?.DisplayName ?? "";
        EditError = null;
        EditHeaders.Clear();

        foreach (var header in profile?.ProxyHeaders ?? [])
            EditHeaders.Add(new ProxyHeaderRowViewModel(this, header));

        IsEditing = true;
        OnPropertyChanged(nameof(EditorTitle));
    }

    internal void RemoveHeader(ProxyHeaderRowViewModel row) => EditHeaders.Remove(row);

    internal async Task SwitchAsync(ServerProfile profile)
    {
        try
        {
            await _profiles.ActivateAsync(profile.Id);
            StatusMessage = $"Switched to {RowName(profile)}.";
            Reload();

            if (_boot != null)
                await _boot.ConnectActiveAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't switch: {ex.Message}";
        }
    }

    internal async Task RemoveAsync(ServerProfile profile)
    {
        var wasActive = _profiles.Active?.Id == profile.Id;

        if (!await _profiles.RemoveAsync(profile.Id))
            return;

        if (_editing?.Id == profile.Id)
            Cancel();

        StatusMessage = wasActive ? $"Removed {RowName(profile)} and signed out of it." : $"Removed {RowName(profile)}.";
        Reload();

        if (wasActive)
            _boot?.OnActiveServerRemoved();
    }

    internal static string RowName(ServerProfile profile)
        => string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.BaseUrl.Host : profile.DisplayName;

    private void OnActiveChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Reload);

    public void Dispose() => _profiles.ActiveChanged -= OnActiveChanged;
}

public sealed partial class ServerRowViewModel(ServerSettingsViewModel owner, ServerProfile profile, bool isActive) : ObservableObject
{
    private DateTime _removeArmedAt;

    public ServerProfile Profile => profile;

    public bool IsActive => isActive;

    public string Name => ServerSettingsViewModel.RowName(profile);

    public string Details
    {
        get
        {
            var parts = new List<string> { profile.BaseUrl.ToString().TrimEnd('/') };

            if (!string.IsNullOrEmpty(profile.UserName))
                parts.Add($"signed in as {profile.UserName}");

            if (profile.ProxyHeaders.Count > 0)
                parts.Add(profile.ProxyHeaders.Count == 1 ? "1 proxy header" : $"{profile.ProxyHeaders.Count} proxy headers");

            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty]
    private string _removeLabel = "Remove";

    [RelayCommand]
    private Task Switch() => owner.SwitchAsync(profile);

    [RelayCommand]
    private void Edit() => owner.OpenEditor(profile);

    /// <summary>Two clicks within 5 s: the first arms it.</summary>
    [RelayCommand]
    private async Task Remove()
    {
        if (DateTime.UtcNow - _removeArmedAt > TimeSpan.FromSeconds(5))
        {
            _removeArmedAt = DateTime.UtcNow;
            RemoveLabel = isActive ? "Sign Out and Remove?" : "Remove?";
            return;
        }

        await owner.RemoveAsync(profile);
    }
}

/// <summary>One proxy header in the editor. A secret's saved value is never shown: left empty, it's kept.</summary>
public sealed partial class ProxyHeaderRowViewModel : ObservableObject
{
    private readonly ServerSettingsViewModel _owner;
    private readonly ServerProxyHeader? _original;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Mask))]
    private bool _isSecret;

    public ProxyHeaderRowViewModel(ServerSettingsViewModel owner, ServerProxyHeader? original)
    {
        _owner = owner;
        _original = original;
        _name = original?.Name ?? "";
        _value = original is { IsSecret: false } ? original.Value : "";
        _isSecret = original?.IsSecret ?? false;
    }

    public char Mask => IsSecret ? '•' : '\0';

    public string ValueWatermark => _original is { IsSecret: true } ? "(saved; leave empty to keep)" : "Value";

    public ServerProxyHeader ToHeader()
    {
        var value = Value;

        if (string.IsNullOrEmpty(value) && _original is { IsSecret: true } && string.Equals(_original.Name, Name.Trim(), StringComparison.OrdinalIgnoreCase))
            value = _original.Value;

        return new ServerProxyHeader(Name.Trim(), value ?? "", IsSecret);
    }

    [RelayCommand]
    private void Remove() => _owner.RemoveHeader(this);
}
