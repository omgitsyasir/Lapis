using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ByteSizeLib;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Saves;
using LANCommander.Launcher.Custom.Devices;
using LANCommander.Launcher.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Saves;

/// <summary>
/// A game's Manage dialog → Saves, in place of upstream's list: each cloud save with the device it came from,
/// its save paths and files (expand a row), and LATEST / ON DEVICE / ROLLBACK / DEBRANCHED tags. Localize puts a
/// save back on this computer; Export Zip writes it to Downloads; Roll Back puts an older save back and uploads it
/// as the newest, so the saves after it are marked debranched. Against a server without
/// <see cref="LapisApi.Features.SaveBranches"/> it lists upstream's saves without the Lapis details.
/// </summary>
public sealed partial class CloudSavesViewModel : ObservableObject, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly Guid _gameId;
    private readonly SaveLineage? _lineage;
    private readonly ILogger? _logger;
    private string? _installDirectory;
    private string _title = "";

    public CloudSavesViewModel(IServiceProvider services, Guid gameId)
    {
        _services = services;
        _gameId = gameId;
        _lineage = services.GetService<SaveLineage>();
        _logger = services.GetService<ILogger<CloudSavesViewModel>>();

        if (_lineage != null)
            _lineage.Changed += OnLineageChanged;
    }

    public ObservableCollection<CloudSaveRow> Saves { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand), nameof(RefreshCommand))]
    private bool _busy;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _loaded;

    [ObservableProperty]
    private bool _isInstalled;

    /// <summary>The server records devices, paths and branches.</summary>
    [ObservableProperty]
    private bool _hasLapisDetails;

    [ObservableProperty]
    private string _totalSizeText = "";

    public bool HasSaves => Saves.Count > 0;

    public bool IsEmpty => Loaded && Saves.Count == 0;

    public string HintText => HasLapisDetails
        ? "Localize puts a save back on this computer. Roll Back does that and uploads it as the newest save; the saves after it are kept, marked debranched."
        : "This server doesn't record devices or save branches, so only the saves themselves are listed.";

    internal Guid GameId => _gameId;

    internal string GameTitle => _title;

    internal string? InstallDirectory => _installDirectory;

    internal bool CanRollback => HasLapisDetails && IsInstalled;

    public async Task LoadAsync()
    {
        try
        {
            var (installed, rows, lapis, total) = await Task.Run(ReadAsync);

            Dispatcher.UIThread.Post(() =>
            {
                IsInstalled = installed;
                HasLapisDetails = lapis;
                Saves.Clear();

                foreach (var row in rows)
                    Saves.Add(row);

                TotalSizeText = total > 0 ? $"{ByteSize.FromBytes(total).ToString("0.#")} total" : "";
                Loaded = true;
                OnPropertyChanged(nameof(HasSaves));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HintText));
                UploadCommand.NotifyCanExecuteChanged();
            });
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[Sync] Couldn't list the saves of {GameId}", _gameId);
            Dispatcher.UIThread.Post(() =>
            {
                Status = "Couldn't list the saves: " + ex.Message;
                Loaded = true;
            });
        }
    }

    private async Task<(bool Installed, List<CloudSaveRow> Rows, bool Lapis, long Total)> ReadAsync()
    {
        using var scope = _services.CreateScope();
        var provider = scope.ServiceProvider;
        var local = await provider.GetRequiredService<GameService>().GetAsync(_gameId);

        _title = local?.Title ?? "";
        _installDirectory = local is { Installed: true, InstallDirectory: { Length: > 0 } folder } ? folder : null;

        var upstream = (await provider.GetRequiredService<SaveService>().Get(_gameId) ?? []).ToList();
        var details = new Dictionary<Guid, CloudSaveInfo>();
        var api = _services.GetService<LapisApiClient>();
        var capabilities = _services.GetService<LapisCapabilityService>();
        var lapis = false;

        if (api is { IsOnline: true } && capabilities?.Has(LapisApi.Features.SaveBranches) == true)
        {
            var result = await api.GetAsync<GameSavesResponse>(LapisApi.Routes.GameSaves(_gameId));

            if (result.Succeeded)
            {
                lapis = true;

                foreach (var save in result.Data!.Saves)
                    details[save.Id] = save;
            }
        }

        var thisDevice = _services.GetService<LapisDevice>()?.DeviceId;
        var onDevice = _lineage?.GetOnDevice(_gameId);
        var ordered = upstream.OrderByDescending(s => s.CreatedOn).ToList();
        var latestId = details.Values.FirstOrDefault(d => d.IsLatest)?.Id ?? ordered.FirstOrDefault()?.Id;

        var rows = ordered.Select(save =>
        {
            details.TryGetValue(save.Id, out var info);

            return new CloudSaveRow(this, save.Id, save.CreatedOn, save.Size, info, save.Id == latestId,
                info?.DeviceId is { } device && device == thisDevice, save.Id == onDevice);
        }).ToList();

        return (_installDirectory != null, rows, lapis, ordered.Sum(s => s.Size));
    }

    private void OnLineageChanged(Guid gameId)
    {
        if (gameId != _gameId)
            return;

        var onDevice = _lineage?.GetOnDevice(_gameId);

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var row in Saves)
                row.IsOnDevice = row.Id == onDevice;
        });
    }

    private bool CanUpload() => !Busy && IsInstalled;

    /// <summary>Uploads what's in the save paths now; it becomes the newest save, built on the ON DEVICE one.</summary>
    [RelayCommand(CanExecute = nameof(CanUpload))]
    private async Task UploadAsync()
    {
        Busy = true;
        Status = "Uploading...";

        try
        {
            await RunSaveServiceAsync(s => s.UploadAsync(_installDirectory!, _gameId));
            Status = "Uploaded.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[Sync] Couldn't upload the save of {GameId}", _gameId);
            Status = "Upload failed: " + ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => LoadAsync();

    private bool CanRefresh() => !Busy;

    internal async Task RunSaveServiceAsync(Func<SaveService, Task> action)
    {
        using var scope = _services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<SaveService>());
    }

    internal void MarkOnDevice(Guid saveId) => _lineage?.SetOnDevice(_gameId, saveId);

    internal SaveLineage? Lineage => _lineage;

    internal LapisApiClient? Api => _services.GetService<LapisApiClient>();

    internal ILogger? Logger => _logger;

    internal void SetStatus(string text) => Dispatcher.UIThread.Post(() => Status = text);

    /// <summary>Any row's two-click confirm disarms the others.</summary>
    internal void DisarmOthers(CloudSaveRow keep)
    {
        foreach (var row in Saves)
        {
            if (row != keep)
                row.Pending = CloudSaveAction.None;
        }
    }

    public void Dispose()
    {
        if (_lineage != null)
            _lineage.Changed -= OnLineageChanged;
    }
}

public enum CloudSaveAction
{
    None,
    Localize,
    Rollback,
    Delete,
}

/// <summary>One cloud save in the Saves section.</summary>
public sealed partial class CloudSaveRow : ObservableObject
{
    private readonly CloudSavesViewModel _owner;
    private readonly CloudSaveInfo? _info;
    private bool _contentsLoaded;

    internal CloudSaveRow(CloudSavesViewModel owner, Guid id, DateTime createdOn, long size, CloudSaveInfo? info, bool isLatest, bool isThisDevice, bool isOnDevice)
    {
        _owner = owner;
        _info = info;
        Id = id;
        CreatedOn = createdOn;
        Size = size;
        IsLatest = isLatest;
        IsThisDevice = isThisDevice;
        _isOnDevice = isOnDevice;

        if (info != null)
        {
            foreach (var path in info.Paths)
                Paths.Add(new CloudSavePathGroup(path));
        }
    }

    public Guid Id { get; }

    public DateTime CreatedOn { get; }

    public long Size { get; }

    public bool IsLatest { get; }

    public bool IsThisDevice { get; }

    public bool IsDebranched => _info?.BranchStatus == SaveBranchStatus.Debranched;

    public bool IsRollback => _info?.IsRollback == true;

    public string TimestampText => CreatedOn.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string SizeText => Size > 0 ? ByteSize.FromBytes(Size).ToString("0.##") : "";

    public bool HasSize => Size > 0;

    /// <summary>"Desk PC · Windows 11 (this computer)", or nothing when the server didn't record a device.</summary>
    public string DeviceText
    {
        get
        {
            if (_info?.DeviceName is not { Length: > 0 } name)
                return _info == null ? "" : "Unknown device";

            return IsThisDevice ? $"{name} (this computer)" : name;
        }
    }

    public string DeviceTip => _info?.DeviceOs ?? "";

    public bool HasDevice => DeviceText.Length > 0;

    /// <summary>"2 save paths · 14 files".</summary>
    public string PathsText
    {
        get
        {
            if (_info is not { Indexed: true })
                return "";

            var paths = _info.Paths.Count;
            var parts = new List<string> { paths == 1 ? "1 save path" : $"{paths} save paths", _info.FileCount == 1 ? "1 file" : $"{_info.FileCount} files" };

            if (_info.RegistryFiles.Count > 0)
                parts.Add("registry");

            return string.Join(" · ", parts);
        }
    }

    public bool CanExpand => _info is { Indexed: true } && (_info.Paths.Count > 0 || _info.RegistryFiles.Count > 0);

    public ObservableCollection<CloudSavePathGroup> Paths { get; } = new();

    public IReadOnlyList<string> RegistryFiles => _info?.RegistryFiles ?? [];

    public bool HasRegistryFiles => RegistryFiles.Count > 0;

    [ObservableProperty]
    private bool _isOnDevice;

    [ObservableProperty]
    private bool _expanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalizeText), nameof(RollbackText), nameof(DeleteText), nameof(IsArmed))]
    private CloudSaveAction _pending;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LocalizeCommand), nameof(ExportCommand), nameof(RollbackCommand), nameof(DeleteCommand))]
    private bool _busy;

    public bool IsArmed => Pending != CloudSaveAction.None;

    public string LocalizeText => Pending == CloudSaveAction.Localize ? "Replace Local Files?" : "Localize";

    public string RollbackText => Pending == CloudSaveAction.Rollback ? "Roll Back Here?" : "Roll Back";

    public string DeleteText => Pending == CloudSaveAction.Delete ? "Delete?" : "Delete";

    public bool CanLocalizeHere => _owner.IsInstalled;

    /// <summary>Rolling back to the newest save would change nothing.</summary>
    public bool CanRollbackHere => _owner.CanRollback && !IsLatest;

    [RelayCommand]
    private async Task ToggleExpandAsync()
    {
        Expanded = !Expanded;

        if (!Expanded || _contentsLoaded || _owner.Api is not { IsOnline: true } api)
            return;

        _contentsLoaded = true;
        var result = await api.GetAsync<CloudSaveInfo>(LapisApi.Routes.SaveContents(Id));

        if (result.Succeeded)
        {
            Paths.Clear();

            foreach (var path in result.Data!.Paths)
                Paths.Add(new CloudSavePathGroup(path));
        }
        else
        {
            _contentsLoaded = false;
        }
    }

    private bool CanAct() => !Busy;

    /// <summary>Two clicks: puts this save's files back in its save paths on this computer.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task LocalizeAsync()
    {
        if (!Arm(CloudSaveAction.Localize))
            return;

        Busy = true;
        _owner.SetStatus("Restoring the save to this computer...");

        try
        {
            await _owner.RunSaveServiceAsync(s => s.DownloadAsync(_owner.InstallDirectory!, _owner.GameId, Id));
            _owner.MarkOnDevice(Id);
            _owner.SetStatus($"The save from {TimestampText} is on this computer now.");
        }
        catch (Exception ex)
        {
            _owner.Logger?.LogError(ex, "[Sync] Couldn't restore save {SaveId}", Id);
            _owner.SetStatus("Couldn't restore it: " + ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Writes the save's zip to the Downloads folder.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ExportAsync()
    {
        _owner.DisarmOthers(this);
        Pending = CloudSaveAction.None;

        if (_owner.Api is not { IsOnline: true } api)
        {
            _owner.SetStatus("Connect to your server to export a save.");
            return;
        }

        Busy = true;

        try
        {
            var bytes = await api.GetBytesAsync($"/api/Saves/{Id}/Download");

            if (bytes == null)
            {
                _owner.SetStatus("The server didn't send the save.");
                return;
            }

            var folder = DownloadsFolder();
            Directory.CreateDirectory(folder);

            var title = string.Concat((string.IsNullOrWhiteSpace(_owner.GameTitle) ? "Save" : _owner.GameTitle).Split(Path.GetInvalidFileNameChars())).Trim();
            var path = UniquePath(Path.Combine(folder, $"{title} save {CreatedOn.ToLocalTime():yyyy-MM-dd HHmm}.zip"));

            await File.WriteAllBytesAsync(path, bytes);
            _owner.SetStatus("Exported to " + path);
        }
        catch (Exception ex)
        {
            _owner.Logger?.LogError(ex, "[Sync] Couldn't export save {SaveId}", Id);
            _owner.SetStatus("Couldn't export it: " + ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// Two clicks: puts this save on this computer, then uploads it as a rollback: the server records it as
    /// the newest save, built on this one, and marks the saves in between debranched.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task RollbackAsync()
    {
        if (!Arm(CloudSaveAction.Rollback) || _owner.Lineage is not { } lineage)
            return;

        Busy = true;
        _owner.SetStatus("Rolling back...");

        try
        {
            await _owner.RunSaveServiceAsync(s => s.DownloadAsync(_owner.InstallDirectory!, _owner.GameId, Id));
            _owner.MarkOnDevice(Id);

            lineage.ArmRollback(_owner.GameId, Id);

            try
            {
                await _owner.RunSaveServiceAsync(s => s.UploadAsync(_owner.InstallDirectory!, _owner.GameId));
            }
            finally
            {
                lineage.DisarmRollback(_owner.GameId);
            }

            _owner.SetStatus($"Rolled back to {TimestampText}. The saves after it are debranched.");
            await _owner.LoadAsync();
        }
        catch (Exception ex)
        {
            _owner.Logger?.LogError(ex, "[Sync] Couldn't roll back to save {SaveId}", Id);
            _owner.SetStatus("Couldn't roll back: " + ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task DeleteAsync()
    {
        if (!Arm(CloudSaveAction.Delete))
            return;

        Busy = true;

        try
        {
            await _owner.RunSaveServiceAsync(s => s.DeleteAsync(Id));
            _owner.SetStatus("Deleted.");
            await _owner.LoadAsync();
        }
        catch (Exception ex)
        {
            _owner.Logger?.LogError(ex, "[Sync] Couldn't delete save {SaveId}", Id);
            _owner.SetStatus("Couldn't delete it: " + ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>The first click arms <paramref name="action"/>; true on the second.</summary>
    private bool Arm(CloudSaveAction action)
    {
        _owner.DisarmOthers(this);

        if (Pending == action)
        {
            Pending = CloudSaveAction.None;
            return true;
        }

        Pending = action;
        return false;
    }

    private static string DownloadsFolder()
    {
        if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("XDG_DOWNLOAD_DIR") is { Length: > 0 } xdg)
            return xdg;

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
            return path;

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);

        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}).zip");

            if (!File.Exists(candidate))
                return candidate;
        }
    }
}

/// <summary>A save path and the files the save holds under it.</summary>
public sealed class CloudSavePathGroup(SavePathContents contents)
{
    public string Path => contents.Path;

    public string Detail
    {
        get
        {
            var parts = new List<string>();

            if (contents.Type == "Registry")
                parts.Add("registry");

            parts.Add(contents.FileCount == 1 ? "1 file" : $"{contents.FileCount} files");

            if (contents.Truncated)
                parts.Add($"first {contents.Files.Count} shown");

            return string.Join(" · ", parts);
        }
    }

    public IReadOnlyList<CloudSaveFile> Files { get; } = contents.Files.Select(f => new CloudSaveFile(f)).ToList();
}

public sealed class CloudSaveFile(SaveFileInfo file)
{
    public string Path => file.Path;

    public string SizeText => ByteSize.FromBytes(file.Size).ToString("0.#");
}
