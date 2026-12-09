using System;
using Avalonia.Controls;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Identity;

public partial class PlayerIdentitySettingsView : UserControl
{
    public PlayerIdentitySettingsView()
    {
        InitializeComponent();
    }
}

/// <summary>Settings → Player Identity, through the settings page extension point; before Integrations.</summary>
public sealed class PlayerIdentitySettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Player Identity";

    public int Order => -10;

    public Control BuildContent() => new PlayerIdentitySettingsView
    {
        DataContext = new PlayerIdentitySettingsViewModel(services.GetRequiredService<LapisPlayerIdentity>(),
            services.GetService<Devices.LapisDevice>(), services.GetService<Devices.LapisDeviceService>()),
    };
}
