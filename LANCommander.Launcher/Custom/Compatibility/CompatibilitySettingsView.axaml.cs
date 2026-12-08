using System;
using Avalonia.Controls;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Compatibility;

public partial class CompatibilitySettingsView : UserControl
{
    public CompatibilitySettingsView()
    {
        InitializeComponent();
    }
}

/// <summary>Settings → Compatibility, after Overlay. Registered on Linux only.</summary>
public sealed class CompatibilitySettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Compatibility";

    public int Order => -4;

    public Control BuildContent() => new CompatibilitySettingsView
    {
        DataContext = new CompatibilitySettingsViewModel(services.GetRequiredService<LapisCompatibility>()),
    };
}
