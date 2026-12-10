using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Saves.Sync;

public partial class SaveBackupSettingsView : UserControl
{
    public SaveBackupSettingsView()
    {
        InitializeComponent();
    }
}

/// <summary>Settings → Save Backups, through the settings page extension point; after Overlay.</summary>
public sealed class SaveBackupSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Save Backups";

    public int Order => -3;

    public Control BuildContent() => new SaveBackupSettingsView
    {
        DataContext = new SaveBackupSettingsViewModel(services.GetRequiredService<LocalSaveFolderSettings>()),
    };
}

/// <summary>Edits <see cref="LocalSaveFolderOptions"/>; each change is saved at once.</summary>
public sealed partial class SaveBackupSettingsViewModel : ObservableObject
{
    private readonly LocalSaveFolderSettings _settings;
    private readonly bool _loading;

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private string? _root;

    [ObservableProperty]
    private decimal? _keep;

    [ObservableProperty]
    private string? _statusMessage;

    public SaveBackupSettingsViewModel(LocalSaveFolderSettings settings)
    {
        _settings = settings;
        _loading = true;

        var current = settings.Current;
        Enabled = current.Enabled;
        Root = current.Root;
        Keep = current.Keep;

        _loading = false;
    }

    public string DefaultRoot => LocalSaveFolderSettings.DefaultRoot;

    partial void OnEnabledChanged(bool value) => Persist();

    partial void OnRootChanged(string? value) => Persist();

    partial void OnKeepChanged(decimal? value) => Persist();

    private void Persist()
    {
        if (_loading)
            return;

        _settings.Save(new LocalSaveFolderOptions
        {
            Enabled = Enabled,
            Root = Root,
            Keep = (int)(Keep ?? LocalSaveFolderOptions.DefaultKeep),
        });

        StatusMessage = !string.IsNullOrWhiteSpace(Root) && !Directory.Exists(Root)
            ? "That folder isn't there now. Backups wait until it is (an unplugged drive, a share that's offline)."
            : null;
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            var root = _settings.Root;
            Directory.CreateDirectory(root);
            Process.Start(new ProcessStartInfo(root) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"The folder couldn't be opened: {ex.Message}";
        }
    }
}
