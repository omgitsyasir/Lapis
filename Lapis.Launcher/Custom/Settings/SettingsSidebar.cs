using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lapis.Launcher.Custom.Boot;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Settings;

/// <summary>The settings page's six sections, in sidebar order.</summary>
public static class LapisSettingsCategories
{
    public const string General = "General & Library";
    public const string Overlays = "Lapis GBE & Overlays";
    public const string Sources = "Sources & Extensions";
    public const string Peers = "P2P Mesh & Peers";
    public const string Servers = "Server & Cloud Sync";
    public const string Social = "Social & Diagnostics";

    /// <summary>Cloud saves live with the server; About with the diagnostics (the names older code used).</summary>
    public const string SaveBackups = Servers;
    public const string About = Social;

    public static readonly IReadOnlyList<string> All = [General, Overlays, Sources, Peers, Servers, Social];
}

/// <summary>A settings card that says which sidebar section it belongs to. Cards that don't go in General.</summary>
public interface ILapisSettingsCategory
{
    string Category { get; }
}

/// <summary>
/// Turns the settings page's single list of cards into a left sidebar of sections
/// (<see cref="LapisSettingsCategories"/>), each showing its own cards. Hooked (<c>CUSTOM:</c>) in
/// <c>SettingsView.axaml.cs</c>: <see cref="Mark"/> on each extension card, <see cref="Apply"/> once they're all
/// added. The cards themselves are moved, not rebuilt, so their bindings and the Save button work as before.
/// Without Lapis (the fixtures) the page stays one list.
/// </summary>
public static class SettingsSidebar
{
    /// <summary>Upstream's built-in cards, by their heading.</summary>
    private static readonly Dictionary<string, string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Games"] = LapisSettingsCategories.General,
        ["Media"] = LapisSettingsCategories.General,
        ["User Interface"] = LapisSettingsCategories.General,
        ["Notifications"] = LapisSettingsCategories.General,
        ["Compatibility"] = LapisSettingsCategories.General,
        ["Plugins"] = LapisSettingsCategories.General,
        ["Updates"] = LapisSettingsCategories.About,
        ["Debug"] = LapisSettingsCategories.About,
    };

    /// <summary>Lapis's cards written before the sidebar, by type name.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["ServerSettingsExtension"] = LapisSettingsCategories.Servers,
        ["IntegrationsSettingsExtension"] = LapisSettingsCategories.Servers,
        ["SourcesSettingsExtension"] = LapisSettingsCategories.Sources,
        ["OverlaySettingsExtension"] = LapisSettingsCategories.Overlays,
        ["PlayerIdentitySettingsExtension"] = LapisSettingsCategories.Overlays,
        ["CompatibilitySettingsExtension"] = LapisSettingsCategories.Overlays,
        ["SaveBackupSettingsExtension"] = LapisSettingsCategories.SaveBackups,
        ["DeveloperOptionsSettingsExtension"] = LapisSettingsCategories.About,
    };

    private static readonly AttachedProperty<string?> CategoryProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("LapisSettingsCategory", typeof(SettingsSidebar));

    /// <summary>Remembers which section an extension's card goes in.</summary>
    public static void Mark(Control card, ISettingsPageExtension extension)
        => card.SetValue(CategoryProperty, CategoryOf(extension));

    public static string CategoryOf(ISettingsPageExtension extension)
        => extension is ILapisSettingsCategory tagged && LapisSettingsCategories.All.Contains(tagged.Category) ? tagged.Category
            : Known.TryGetValue(extension.GetType().Name, out var known) ? known
            : LapisSettingsCategories.General;

    /// <summary>The section of a card on the page: its mark, else its heading, else General.</summary>
    public static string CategoryOf(Control card)
        => card.GetValue(CategoryProperty) is { } marked ? marked
            : Heading(card) is { } heading && BuiltIn.TryGetValue(heading, out var builtIn) ? builtIn
            : LapisSettingsCategories.General;

    public static void Apply(UserControl page, StackPanel sections)
    {
        if (LapisBoot.For(App.Services) == null)
            return;

        Build(sections);
    }

    /// <summary>Regroups <paramref name="sections"/> and puts the sidebar beside it; the result's sections by name.</summary>
    public static IReadOnlyDictionary<string, StackPanel> Build(StackPanel sections)
    {
        if (sections.Parent is not ScrollViewer scroll || scroll.Parent is not Grid grid)
            return new Dictionary<string, StackPanel>();

        var groups = LapisSettingsCategories.All.ToDictionary(c => c, c => new StackPanel { Spacing = 24, IsVisible = false });

        foreach (var card in sections.Children.OfType<Border>().ToList())
        {
            sections.Children.Remove(card);
            groups[CategoryOf(card)].Children.Add(card);
        }

        foreach (var group in groups.Values)
            sections.Children.Add(group);

        var list = new ListBox
        {
            ItemsSource = LapisSettingsCategories.All.Where(c => groups[c].Children.Count > 0).ToList(),
            Margin = new Thickness(16, 24, 8, 24),
            Background = Brushes.Transparent,
        };

        list.SelectionChanged += (_, _) =>
        {
            var chosen = list.SelectedItem as string;

            foreach (var (name, group) in groups)
                group.IsVisible = name == chosen;

            scroll.Offset = default;
        };

        list.SelectedIndex = 0;

        var row = Grid.GetRow(scroll);
        grid.Children.Remove(scroll);

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") };
        Grid.SetRow(layout, row);

        var rail = new Border
        {
            Child = list,
            BorderThickness = new Thickness(0, 0, 1, 0),
        };

        if (Application.Current?.TryFindResource("HairlineBorderBrush", out var brush) == true && brush is IBrush hairline)
            rail.BorderBrush = hairline;

        layout.Children.Add(rail);
        Grid.SetColumn(scroll, 1);
        layout.Children.Add(scroll);
        grid.Children.Add(layout);

        return groups;
    }

    private static string? Heading(Control card)
        => card is Border { Child: StackPanel stack } && stack.Children.FirstOrDefault() is TextBlock heading ? heading.Text : null;
}
