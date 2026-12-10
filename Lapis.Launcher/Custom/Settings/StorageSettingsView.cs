using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Plugins.Extensions;
using Lapis.Launcher.Views.Components;
using Lapis.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Settings;

/// <summary>
/// Settings → General &amp; Storage → Storage: the folder new games are installed into (Discover's external tools
/// get it as <c>{installDir}</c>). Saved at once in lapis.db (<see cref="LocalLibrarySettings"/>), and scanned
/// for games like the install directories.
/// </summary>
public sealed class StorageSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "Storage";

    public int Order => -20;

    public string Category => LapisSettingsCategories.General;

    public Control BuildContent()
    {
        var library = services.GetRequiredService<LocalLibrarySettings>();
        var installDirectories = services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories;

        var picker = new PathPicker
        {
            Mode = PathPickerMode.Directory,
            DialogTitle = "Folder for new games",
            Text = library.Current.DefaultInstallDirectory ?? "",
            Watermark = library.InstallDirectory(installDirectories),
        };

        picker.PropertyChanged += (_, e) =>
        {
            if (e.Property == PathPicker.TextProperty)
                library.SetDefaultInstallDirectory(picker.Text);
        };

        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Default install folder", Opacity = 0.7 },
                picker,
                new TextBlock
                {
                    Text = "Where games from Discover's external tools are installed, each in its own folder. Leave empty to use the first install directory. Lapis looks for games in it like the install directories.",
                    Opacity = 0.5,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
    }
}
