using System;
using Avalonia.Controls;
using LANCommander.Launcher.Custom.Compatibility;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Overlay;

public partial class GameRuntimeManageView : UserControl
{
    public GameRuntimeManageView()
    {
        InitializeComponent();
    }
}

/// <summary>Manage → Lapis Runtime, through the Manage dialog's section extension point.</summary>
public sealed class GameRuntimeManageSection(IServiceProvider services) : IGameManageSectionExtension
{
    public string Title => "Lapis Runtime";

    public string IconValue => "GameController";

    public int Order => 100;

    public Control BuildContent(Guid gameId)
    {
        var runtime = new GameRuntimeManageView
        {
            DataContext = new GameRuntimeOverridesViewModel(gameId, services.GetRequiredService<LapisRuntimeOverrides>()),
        };

        // Linux: the game's compatibility runner and prefix below the runtime settings
        if (!LapisCompatibility.IsSupported || services.GetService<LapisCompatibility>() is not { } compatibility)
            return runtime;

        return new StackPanel
        {
            Spacing = 24,
            Children =
            {
                runtime,
                new GameCompatibilityView { DataContext = new GameCompatibilityViewModel(gameId, compatibility) },
            },
        };
    }
}
