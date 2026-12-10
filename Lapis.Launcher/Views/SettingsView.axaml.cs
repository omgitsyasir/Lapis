using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        AppendPluginSections();
        Custom.Settings.SettingsSidebar.Apply(this, SectionsPanel); // CUSTOM: Lapis settings sidebar
    }

    /// <summary>
    /// Appends any plugin settings sections beneath the built-in sections, styled to
    /// match the surrounding cards so extensions look native.
    /// </summary>
    private void AppendPluginSections()
    {
        var extensions = App.Services?
            .GetServices<ISettingsPageExtension>()
            .OrderBy(c => c.Order)
            .ToList();

        if (extensions == null || extensions.Count == 0)
            return;

        foreach (var extension in extensions)
        {
            Control content;

            try
            {
                content = extension.BuildContent();
            }
            catch
            {
                // A misbehaving plugin must not break the settings page.
                continue;
            }

            var header = new TextBlock
            {
                Text = extension.Title,
                FontWeight = FontWeight.SemiBold,
            };

            if (this.TryFindResource("FontSizeSection", out var size) && size is double fontSize)
                header.FontSize = fontSize;

            var stack = new StackPanel { Spacing = 12 };
            stack.Children.Add(header);
            stack.Children.Add(content);

            // The same Card style as the built-in sections
            var card = new Border
            {
                Padding = new Avalonia.Thickness(16),
                Child = stack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };

            card.Classes.Add("Card");
            Custom.Settings.SettingsSidebar.Mark(card, extension); // CUSTOM: which sidebar section

            SectionsPanel.Children.Add(card);
        }
    }
}
