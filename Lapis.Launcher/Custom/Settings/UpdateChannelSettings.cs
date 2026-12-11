using System;
using Avalonia.Controls;
using Lapis.Launcher.Custom.Updates;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Settings;

/// <summary>Settings → General &amp; Library → Updates channel: Stable (releases) or Dev (the rolling dev-latest build).</summary>
public sealed class UpdateChannelSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Update channel";

    public int Order => -19;

    public string Category => LapisSettingsCategories.General;

    public Control BuildContent()
    {
        var settings = services.GetRequiredService<LapisUpdateSettings>();

        var toggle = new CheckBox
        {
            Content = "Receive development builds (dev branch)",
            IsChecked = settings.Channel == UpdateChannel.Dev,
        };

        toggle.IsCheckedChanged += (_, _) => settings.SetChannel(toggle.IsChecked == true ? UpdateChannel.Dev : UpdateChannel.Stable);

        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                toggle,
                new TextBlock
                {
                    Text = "Off (Stable): updates come from tagged releases. On: every new build of the dev branch is offered, which may be unfinished. Check for updates under Social & Diagnostics.",
                    Opacity = 0.5,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
            },
        };
    }
}
