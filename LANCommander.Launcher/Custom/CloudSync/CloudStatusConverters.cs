using Avalonia.Data.Converters;

namespace LANCommander.Launcher.Custom.CloudSync;

/// <summary>Icon, label and modifier class for a <see cref="CloudSyncStatus"/>.</summary>
public static class CloudStatusConverters
{
    /// <summary>The Phosphor icon name (Regular weight).</summary>
    public static readonly IValueConverter Icon = new FuncValueConverter<CloudSyncStatus, string>(status => status switch
    {
        CloudSyncStatus.Syncing => "ArrowsClockwise",
        CloudSyncStatus.Offline => "CloudSlash",
        CloudSyncStatus.Error => "CloudWarning",
        _ => "CloudCheck",
    });

    public static readonly IValueConverter Text = new FuncValueConverter<CloudSyncStatus, string>(status => status switch
    {
        CloudSyncStatus.Syncing => "Syncing...",
        CloudSyncStatus.Offline => "Offline",
        CloudSyncStatus.Error => "Error",
        _ => "Up to date",
    });

    public static readonly IValueConverter IsSyncing = new FuncValueConverter<CloudSyncStatus, bool>(s => s == CloudSyncStatus.Syncing);

    public static readonly IValueConverter IsError = new FuncValueConverter<CloudSyncStatus, bool>(s => s == CloudSyncStatus.Error);

    public static readonly IValueConverter IsOffline = new FuncValueConverter<CloudSyncStatus, bool>(s => s == CloudSyncStatus.Offline);
}
