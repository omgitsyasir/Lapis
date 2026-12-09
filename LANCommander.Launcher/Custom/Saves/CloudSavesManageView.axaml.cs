using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Saves;

public partial class CloudSavesManageView : UserControl
{
    public CloudSavesManageView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (DataContext is CloudSavesViewModel { Loaded: false } viewModel)
            _ = viewModel.LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>
/// The Manage dialog's Saves section, in place of upstream's (whose block in <c>GameActionBarViewModel</c> skips
/// itself when <see cref="ReplacesUpstream"/> is true). First of the extension sections.
/// </summary>
public sealed class CloudSavesManageSection(IServiceProvider services) : IGameManageSectionExtension
{
    public string Title => "Saves";

    public string IconValue => "FloppyDisk";

    public int Order => 0;

    public Control BuildContent(Guid gameId) => new CloudSavesManageView { DataContext = new CloudSavesViewModel(services, gameId) };

    /// <summary>True when this section is registered, so upstream's Saves section stays out.</summary>
    public static bool ReplacesUpstream(IServiceProvider? services)
    {
        try
        {
            return services?.GetService<CloudSavesManageSection>() != null;
        }
        catch
        {
            return false;
        }
    }
}

public static class CloudSaveConverters
{
    public static readonly IValueConverter IsLocalize = new FuncValueConverter<CloudSaveAction, bool>(a => a == CloudSaveAction.Localize);

    public static readonly IValueConverter IsRollback = new FuncValueConverter<CloudSaveAction, bool>(a => a == CloudSaveAction.Rollback);
}
