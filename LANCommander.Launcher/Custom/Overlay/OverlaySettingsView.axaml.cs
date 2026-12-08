using System;
using Avalonia.Controls;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Overlay;

public partial class OverlaySettingsView : UserControl
{
    public OverlaySettingsView()
    {
        InitializeComponent();
    }
}

/// <summary>Settings → Overlay, after Player Identity.</summary>
public sealed class OverlaySettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Overlay";

    public int Order => -5;

    public Control BuildContent() => new OverlaySettingsView
    {
        DataContext = new OverlaySettingsViewModel(services.GetRequiredService<LapisOverlayOptions>(), services.GetService<LapisRuntimeOverrides>()),
    };
}
