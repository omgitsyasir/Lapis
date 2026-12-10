using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom.Settings;
using Lapis.Launcher.Plugins.Extensions;
using Lapis.Launcher.Services;
using Lapis.Launcher.Views;
using Lapis.SDK.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Updates;

public partial class LapisUpdatesView : UserControl
{
    public LapisUpdatesView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as LapisUpdatesViewModel)?.Attach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as LapisUpdatesViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRepositoryLostFocus(object? sender, RoutedEventArgs e) => (DataContext as LapisUpdatesViewModel)?.SaveRepository();
}

/// <summary>Settings → About → Lapis Updates.</summary>
public sealed class LapisUpdatesSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Lapis Updates";

    public int Order => -30;

    public string Category => LapisSettingsCategories.About;

    public Control BuildContent() => new LapisUpdatesView
    {
        DataContext = new LapisUpdatesViewModel(services.GetRequiredService<GitHubReleaseUpdateService>(),
            services.GetRequiredService<LapisUpdateSettings>(), services),
    };
}

/// <summary>The updates card: the running version, the last check, and Update &amp; Restart.</summary>
public sealed partial class LapisUpdatesViewModel : ObservableObject
{
    private readonly GitHubReleaseUpdateService _updates;
    private readonly LapisUpdateSettings _settings;
    private readonly IServiceProvider? _services;
    private bool _attached;

    [ObservableProperty] private string? _statusText;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private string? _repository;
    [ObservableProperty] private string? _repositoryError;
    [ObservableProperty] private bool _checkOnStartup;

    public LapisUpdatesViewModel(GitHubReleaseUpdateService updates, LapisUpdateSettings settings, IServiceProvider? services = null)
    {
        _updates = updates;
        _settings = settings;
        _services = services;

        _repository = settings.Current.Repository;
        _checkOnStartup = settings.CheckOnStartup;

        Refresh();
    }

    public string CurrentVersionText => $"Running Lapis v{_updates.CurrentVersionText}";

    public string DefaultRepository => LapisUpdateSettings.DefaultRepository;

    private UpdateCheckResult Latest => _updates.Latest;

    public bool IsAvailable => Latest.Status == UpdateCheckStatus.Available;

    /// <summary>Windows, installed by the Lapis installer, and the release has one.</summary>
    public bool CanUpdateInPlace => Latest.CanInstall && _updates.IsInstalledCopy;

    public bool ShowPortableNotice => Latest.CanInstall && !_updates.IsInstalledCopy;

    public string AvailableTitle => Latest.Release is { } release
        ? $"Lapis v{release.Version} · {release.Name ?? release.TagName}" + (release.PublishedAt is { } when ? $" · {when.LocalDateTime:d}" : "")
        : string.Empty;

    public string ReleaseNotes => ReleaseNotesSummary.Summarize(Latest.Release?.Body);

    public void Attach()
    {
        if (_attached)
            return;

        _attached = true;
        _updates.Changed += OnChanged;
        Refresh();
    }

    public void Detach()
    {
        _attached = false;
        _updates.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        if (!IsDownloading)
            StatusText = Latest.Status == UpdateCheckStatus.Unknown ? null : Latest.Message;

        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanUpdateInPlace));
        OnPropertyChanged(nameof(ShowPortableNotice));
        OnPropertyChanged(nameof(AvailableTitle));
        OnPropertyChanged(nameof(ReleaseNotes));
    }

    partial void OnCheckOnStartupChanged(bool value) => _settings.SetCheckOnStartup(value);

    public void SaveRepository()
    {
        if (_settings.SetRepository(Repository))
        {
            RepositoryError = null;
            Repository = _settings.Current.Repository;
        }
        else
        {
            RepositoryError = "Enter a GitHub repository as owner/name, e.g. " + LapisUpdateSettings.DefaultRepository + ".";
        }
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "Checking for updates...";

        try
        {
            await _updates.CheckAsync();
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    [RelayCommand]
    private void OpenRelease()
    {
        var url = Latest.Release?.HtmlUrl is { } html && html.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? html
            : _updates.ReleasesUrl;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger()?.LogDebug(ex, "[Updates] Couldn't open {Url}", url);
        }
    }

    /// <summary>Downloads the installer, starts it silently and closes Lapis; the installer upgrades and restarts it.</summary>
    [RelayCommand]
    private async Task UpdateAndRestartAsync()
    {
        var result = Latest;

        if (IsBusy || !result.CanInstall || !_updates.IsInstalledCopy)
            return;

        if (!await ConfirmInstallsCanStopAsync())
            return;

        IsBusy = true;
        IsDownloading = true;
        DownloadPercent = 0;
        StatusText = $"Downloading Lapis v{result.Release?.Version}...";

        string installer;

        try
        {
            installer = await _updates.DownloadAsync(result, new Progress<(long Received, long Total)>(p =>
            {
                if (p.Total > 0)
                {
                    DownloadPercent = 100d * p.Received / p.Total;
                    StatusText = $"Downloading Lapis v{result.Release?.Version} ({p.Received / 1_048_576d:0.0} of {p.Total / 1_048_576d:0.0} MB)...";
                }
            }));
        }
        catch (Exception ex)
        {
            Logger()?.LogWarning(ex, "[Updates] The update couldn't be downloaded");
            IsBusy = false;
            IsDownloading = false;
            StatusText = $"The update couldn't be downloaded: {ex.Message}";
            return;
        }

        try
        {
            StatusText = "Starting the installer...";

            if (_updates.StartInstaller(installer) == null)
                throw new InvalidOperationException("The installer didn't start.");
        }
        catch (Exception ex)
        {
            Logger()?.LogError(ex, "[Updates] Couldn't start {Installer}", installer);
            IsBusy = false;
            IsDownloading = false;
            StatusText = $"The installer couldn't start: {ex.Message}";
            return;
        }

        ExitForUpdate();
    }

    /// <summary>Closes the launcher so the installer can replace its files; it starts the new one when done.</summary>
    private static void ExitForUpdate()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        foreach (var trayIcon in TrayIcon.GetIcons(Application.Current) ?? [])
            trayIcon.IsVisible = false;

        // The updated launcher may start while this one is still shutting down
        SingleInstanceService.ReleaseInstanceLock();

        if (desktop.MainWindow is MainWindow main)
            main.ExitApplication();

        desktop.Shutdown();
    }

    private async Task<bool> ConfirmInstallsCanStopAsync()
    {
        var unfinished = _services?.GetService<InstallService>()?.Queue
            .Where(i => i.Status is not (InstallStatus.Complete or InstallStatus.Failed or InstallStatus.Canceled))
            .ToList();

        if (unfinished is not { Count: > 0 })
            return true;

        var games = unfinished.Count == 1 ? unfinished[0].Title : $"{unfinished.Count} games";

        return await AlertOverlay.ConfirmAsync("Installs in Progress",
            $"{games} {(unfinished.Count == 1 ? "is" : "are")} still installing or waiting to install. " +
            "Updating closes Lapis, which stops the downloads; you will need to start them again afterwards.",
            "Update Anyway");
    }

    private ILogger? Logger() => _services?.GetService<ILogger<LapisUpdatesViewModel>>();
}
