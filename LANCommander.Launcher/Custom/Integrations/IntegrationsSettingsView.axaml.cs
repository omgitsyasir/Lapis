using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using LANCommander.Launcher.Plugins.Extensions;

namespace LANCommander.Launcher.Custom.Integrations;

public partial class IntegrationsSettingsView : UserControl
{
    public IntegrationsSettingsView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>Settings → Integrations, through the settings page extension point.</summary>
public sealed class IntegrationsSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Integrations";

    public int Order => 0;

    public Control BuildContent() => new IntegrationsSettingsView
    {
        DataContext = new IntegrationsSettingsViewModel(services),
    };
}

public static class IntegrationsConverters
{
    public static readonly IValueConverter ResultBrush = new FuncValueConverter<bool, IBrush?>(succeeded =>
        Application.Current?.TryFindResource(succeeded ? "SuccessTextBrush" : "ErrorTextBrush", out var brush) == true
            ? brush as IBrush
            : null);
}
