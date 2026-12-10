using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Lapis.Launcher.Custom.Discover;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Settings;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Plugins.Extensions;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>The settings sidebar's grouping, and the GUID-named folder title fallback.</summary>
public class SettingsSidebarTests
{
    private sealed class Plain : ISettingsPageExtension
    {
        public string Title => "Plain";
        public int Order => 0;
        public Control BuildContent() => new TextBlock();
    }

    private static Border Card(string heading) => new() { Child = new StackPanel { Children = { new TextBlock { Text = heading } } } };

    [Fact]
    public void Extensions_go_in_their_own_section_else_their_known_one_else_general()
    {
        Assert.Equal(LapisSettingsCategories.Sources, SettingsSidebar.CategoryOf(new SourcesSettingsExtension(null!)));
        Assert.Equal(LapisSettingsCategories.General, SettingsSidebar.CategoryOf(new StorageSettingsExtension(null!)));
        Assert.Equal(LapisSettingsCategories.General, SettingsSidebar.CategoryOf(new Plain()));
        Assert.Equal(
            ["General & Storage", "Servers", "Sources", "Overlays & Emulators", "Save Backups", "About"],
            LapisSettingsCategories.All);
    }

    [AvaloniaFact]
    public void Build_groups_the_cards_and_puts_the_sidebar_beside_them()
    {
        var sections = new StackPanel();
        var status = new TextBlock { Text = "status" };
        sections.Children.Add(status);

        var games = Card("Games");
        var updates = Card("Updates");
        var tools = Card("External Tools");
        SettingsSidebar.Mark(tools, new SourcesSettingsExtension(null!));

        sections.Children.Add(games);
        sections.Children.Add(updates);
        sections.Children.Add(tools);

        var scroll = new ScrollViewer { Content = sections };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var groups = SettingsSidebar.Build(sections);

        Assert.Contains(status, sections.Children);
        Assert.Contains(games, groups[LapisSettingsCategories.General].Children);
        Assert.Contains(updates, groups[LapisSettingsCategories.About].Children);
        Assert.Contains(tools, groups[LapisSettingsCategories.Sources].Children);

        var layout = Assert.IsType<Grid>(Assert.Single(grid.Children));
        Assert.Equal(1, Grid.GetRow(layout));
        var list = layout.Children.OfType<Border>().Select(b => b.Child).OfType<ListBox>().Single();
        Assert.Equal(["General & Storage", "Sources", "About"], list.ItemsSource!.Cast<string>());

        Assert.True(groups[LapisSettingsCategories.General].IsVisible);
        Assert.False(groups[LapisSettingsCategories.Sources].IsVisible);

        list.SelectedItem = LapisSettingsCategories.Sources;
        Assert.True(groups[LapisSettingsCategories.Sources].IsVisible);
        Assert.False(groups[LapisSettingsCategories.General].IsVisible);
    }

    [Fact]
    public void Discover_pages_are_told_apart()
    {
        Assert.False(DiscoverRail.IsDiscoverPage(null));
        Assert.False(DiscoverRail.IsDiscoverPage("Library"));
    }

    [Theory]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
    [InlineData("3F2504E04F8911D39A0C0305E82C3301", true)]
    [InlineData("deadbeefcafebabe1234", true)]
    [InlineData("Portal 2", false)]
    [InlineData("1091500", false)]
    public void Id_like_folder_names_are_recognised(string name, bool expected)
        => Assert.Equal(expected, LocalFolderTitle.IsIdLike(name));

    [Theory]
    [InlineData("Hercules-Win64-Shipping.exe", "Hercules")]
    [InlineData("MyCoolGame_x64.exe", "My Cool Game")]
    [InlineData("space-shooter.exe", "space shooter")]
    public void Program_names_are_tidied_into_titles(string file, string expected)
        => Assert.Equal(expected, LocalFolderTitle.Tidy(Path.GetFileNameWithoutExtension(file)));

    [Theory]
    [InlineData("LEGO\u00AE Batman\u2122: Legacy of the Dark Knight", "LEGO Batman: Legacy of the Dark Knight")]
    [InlineData("LEGO\uFFFD Batman\uFFFD: Legacy", "LEGO Batman: Legacy")]
    [InlineData("Plain Name", "Plain Name")]
    public void Trademark_signs_are_taken_out_of_product_names(string product, string expected)
        => Assert.Equal(expected, LocalFolderTitle.CleanProduct(product));

    [Fact]
    public void A_guid_folder_takes_its_title_from_a_named_sub_folder_or_its_program()
    {
        var root = Path.Combine(Path.GetTempPath(), "lapis-title-" + Guid.NewGuid().ToString("N"));

        try
        {
            var named = Path.Combine(root, Guid.NewGuid().ToString());
            Directory.CreateDirectory(Path.Combine(named, "Voidling Bound"));
            File.WriteAllBytes(Path.Combine(named, "Voidling Bound", "Voidling.exe"), [0]);
            File.WriteAllText(Path.Combine(named, "Run Me!.bat"), "@echo off");

            var program = Path.Combine(root, Guid.NewGuid().ToString());
            Directory.CreateDirectory(program);
            File.WriteAllBytes(Path.Combine(program, "Hercules-Win64-Shipping.exe"), [0]);

            // A generic folder name gives way to its program; redistributables and uninstallers don't count
            var retail = Path.Combine(root, Guid.NewGuid().ToString());
            Directory.CreateDirectory(Path.Combine(retail, "Retail"));
            Directory.CreateDirectory(Path.Combine(retail, "Uninstall"));
            File.WriteAllBytes(Path.Combine(retail, "Retail", "007FirstLight.exe"), [0]);
            File.WriteAllBytes(Path.Combine(retail, "Uninstall", "unins000.exe"), [0]);

            var redist = Path.Combine(root, Guid.NewGuid().ToString());
            Directory.CreateDirectory(Path.Combine(redist, "Redist"));
            Directory.CreateDirectory(Path.Combine(redist, "Solarpunk"));
            File.WriteAllBytes(Path.Combine(redist, "Redist", "PhysX_9.08.14_SystemSoftware.exe"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(redist, "Solarpunk", "Solarpunk.exe"), [0]);

            Assert.Equal("007 First Light", LocalFolderTitle.For(retail, Path.GetFileName(retail)));
            Assert.Equal("Solarpunk", LocalFolderTitle.For(redist, Path.GetFileName(redist)));

            var named2 = Path.GetFileName(named);
            Assert.Equal("Voidling Bound", LocalFolderTitle.For(named, named2));
            Assert.Equal("Hercules", LocalFolderTitle.For(program, Path.GetFileName(program)));
            Assert.Equal("Portal 2", LocalFolderTitle.For(program, "Portal 2"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
