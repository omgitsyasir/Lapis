using System;
using Avalonia.Controls;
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

    public Control BuildContent(Guid gameId) => new GameRuntimeManageView
    {
        DataContext = new GameRuntimeOverridesViewModel(gameId, services.GetRequiredService<LapisRuntimeOverrides>()),
    };
}
