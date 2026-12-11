using Lapis.Launcher.Core.Saves;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Plugins.Extensions;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Saves.Sync;

public partial class GameSaveBackupView : UserControl
{
    public GameSaveBackupView()
    {
        InitializeComponent();
    }
}

/// <summary>Manage → Save Backups, after the cloud saves section.</summary>
public sealed class GameSaveBackupManageSection(IServiceProvider services) : IGameManageSectionExtension
{
    public string Title => "Save Backups";

    public string IconValue => "ClockCounterClockwise";

    public int Order => 1;

    public Control BuildContent(Guid gameId)
    {
        var model = new GameSaveBackupViewModel(gameId,
            services.GetRequiredService<SaveSyncCoordinator>(),
            services.GetRequiredService<GameRecordStore>(),
            services.GetService<LocalFolderSync>(),
            services.GetService<GameClient>());

        _ = model.LoadAsync();

        return new GameSaveBackupView { DataContext = model };
    }
}

/// <param name="Policy">The policy it sets; null for the launcher's default.</param>
public sealed record SaveBackupChoice(string Label, SaveSyncPolicy? Policy);

public sealed partial class GameSaveBackupViewModel(
    Guid gameId,
    SaveSyncCoordinator coordinator,
    GameRecordStore records,
    LocalFolderSync? folder,
    GameClient? games) : ObservableObject
{
    private Guid _recordId;
    private bool _loading = true;

    public ObservableCollection<SaveBackupChoice> Choices { get; } = new();

    [ObservableProperty]
    private SaveBackupChoice? _selectedChoice;

    [ObservableProperty]
    private bool _isAvailable;

    [ObservableProperty]
    private string _description = "Loading...";

    [ObservableProperty]
    private string? _lastSyncText;

    [ObservableProperty]
    private string? _snapshotText;

    [ObservableProperty]
    private string? _status;

    public async Task LoadAsync()
    {
        try
        {
            var target = await coordinator.ResolveAsync(gameId);

            await Dispatcher.UIThread.InvokeAsync(() => Show(target));
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Description = $"Save backups couldn't be read: {ex.Message}");
        }
    }

    private void Show(SaveSyncTarget? target)
    {
        _loading = true;

        if (target == null)
        {
            IsAvailable = false;
            Description = "Save backups start once the game is installed on this computer and Lapis has recorded it.";
            _loading = false;
            return;
        }

        _recordId = target.RecordId;
        IsAvailable = true;

        var serverGame = target.SdkSyncsServer;

        Description = serverGame
            ? "This game's saves already sync with its server each time you play. Lapis can also keep copies in your save backup folder (Settings → Save Backups)."
            : "Lapis keeps copies of this game's saves in your save backup folder (Settings → Save Backups) each time you stop playing, and restores the newest before you play.";

        if (target.SavePaths.Count == 0)
            Description += " It has no save paths yet, so there's nothing to back up.";

        var folderOnly = new SaveSyncPolicy { Providers = [LocalFolderSync.ProviderKey] };

        Choices.Clear();
        Choices.Add(new SaveBackupChoice(serverGame ? "Default (server sync only)" : "Default (save folder)", null));
        Choices.Add(new SaveBackupChoice(serverGame ? "Server sync and save folder" : "Save folder", folderOnly));
        Choices.Add(new SaveBackupChoice(serverGame ? "Server sync only" : "Off", new SaveSyncPolicy { Disabled = true }));

        SelectedChoice = target.Policy switch
        {
            null => Choices[0],
            { Disabled: true } => Choices[2],
            _ => Choices[1],
        };

        ShowState(target);
        _loading = false;
    }

    private void ShowState(SaveSyncTarget target)
    {
        var last = coordinator.LastSync(target.RecordId);

        LastSyncText = last == null
            ? "Not synced yet."
            : $"{last.SyncedOn.ToLocalTime():g}: save from {last.SavedOn.ToLocalTime():g} ({ProviderName(last.Provider)})";

        var count = folder?.List(target).Count ?? 0;
        SnapshotText = count == 0 ? "No copies in the save folder." : $"{count} {(count == 1 ? "copy" : "copies")} in the save folder.";
    }

    private string ProviderName(string key)
        => coordinator.Providers.FirstOrDefault(p => p.Key == key)?.DisplayName ?? key;

    partial void OnSelectedChoiceChanged(SaveBackupChoice? value)
    {
        if (_loading || value == null || _recordId == Guid.Empty)
            return;

        _ = SaveChoiceAsync(value);
    }

    private async Task SaveChoiceAsync(SaveBackupChoice choice)
    {
        try
        {
            await records.SetSaveSyncPolicyAsync(_recordId, choice.Policy);
            Status = "Saved.";
        }
        catch (Exception ex)
        {
            Status = $"The choice couldn't be saved: {ex.Message}";
        }
    }

    [RelayCommand]
    private Task BackUpAsync() => RunAsync(() => coordinator.BackUpAsync(gameId), "Backing up...");

    [RelayCommand]
    private Task RestoreAsync() => RunAsync(() => coordinator.RestoreAsync(gameId), "Restoring...");

    private async Task RunAsync(Func<Task<SaveSyncOutcome>> sync, string working)
    {
        if (games?.IsRunning(gameId) == true)
        {
            Status = "Stop the game first.";
            return;
        }

        Status = working;

        try
        {
            var outcome = await sync();

            Status = outcome switch
            {
                SaveSyncOutcome.BackedUp => "Backed up.",
                SaveSyncOutcome.Restored => "Restored the newest save.",
                SaveSyncOutcome.RestoredWithConflict => "Restored the newest save; the one here was kept in SaveBackups/Conflicts.",
                SaveSyncOutcome.KeptLocal => "The save here is newer than every copy, so it was kept.",
                SaveSyncOutcome.UpToDate => "Already up to date.",
                SaveSyncOutcome.Skipped => "Nothing to sync with: check the choice above and Settings → Save Backups.",
                _ => "Sync failed; see the log.",
            };

            if (await coordinator.ResolveAsync(gameId) is { } target)
                ShowState(target);
        }
        catch (Exception ex)
        {
            Status = $"Sync failed: {ex.Message}";
        }
    }
}
