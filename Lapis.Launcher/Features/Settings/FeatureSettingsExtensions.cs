using System;
using Avalonia.Controls;
using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Custom.Drivers;
using Lapis.Launcher.Custom.Settings;
using Lapis.Launcher.Custom.Transfers;
using Lapis.Launcher.Drivers.Gbe;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Features.Settings;

/// <summary>Settings → P2P Mesh &amp; Peers.</summary>
public sealed class P2PSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Peers";

    public int Order => 0;

    public string Category => LapisSettingsCategories.Peers;

    public Control BuildContent()
    {
        var model = new P2PSettingsViewModel(services.GetService<IP2PService>());
        _ = model.LoadAsync();
        return new P2PSettingsView { DataContext = model };
    }
}

/// <summary>Settings → Sources &amp; Extensions → Extension Store.</summary>
public sealed class ExtensionStoreSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Extension Store";

    public int Order => 10;

    public string Category => LapisSettingsCategories.Sources;

    public Control BuildContent()
    {
        var model = new ExtensionStoreViewModel(services.GetService<ExtensionManager>());
        _ = model.LoadAsync();
        return new ExtensionStoreView { DataContext = model };
    }
}

/// <summary>Settings → Social &amp; Diagnostics → Discord.</summary>
public sealed class SocialSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Discord";

    public int Order => -10;

    public string Category => LapisSettingsCategories.Social;

    public Control BuildContent() => new SocialSettingsView { DataContext = new SocialSettingsViewModel(services.GetService<LapisSocialSettings>()) };
}

/// <summary>Settings → Lapis GBE &amp; Overlays → the default overlay.</summary>
public sealed class GbeSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Lapis GBE";

    public int Order => -30;

    public string Category => LapisSettingsCategories.Overlays;

    public Control BuildContent() => new GbeSettingsView { DataContext = new GbeSettingsViewModel(services.GetService<LapisOverlayPreferences>(), services.GetService<IGbeBinarySource>()) };
}
