using System;
using Avalonia.Controls;
using LANCommander.Launcher.Custom.Views;
using LANCommander.Launcher.Plugins.Extensions;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// The game page's Achievements tab, through the plugin tab extension point. The tab follows the page's
/// game as it changes (the page adds extension tabs once and reuses them).
/// </summary>
public sealed class AchievementsTabExtension : IGameDetailTabExtension
{
    public string Header => "Achievements";

    public int Order => 0;

    public Control BuildContent(Guid gameId) => new AchievementsTabView { FallbackGameId = gameId };
}
