using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Features.GameDetail;

public partial class GameDetailPageView : UserControl
{
    private GameDetailPageViewModel? _model;
    private Guid _built;

    public GameDetailPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_model != null)
            _model.PropertyChanged -= OnModelChanged;

        _model = DataContext as GameDetailPageViewModel;

        if (_model != null)
        {
            _model.PropertyChanged += OnModelChanged;
            BuildExtensions();
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameDetailPageViewModel.Tab) or nameof(GameDetailPageViewModel.Game))
            BuildExtensions();
    }

    /// <summary>
    /// Lapis's tabs and Manage sections take only a game id (<see cref="IGameDetailTabExtension"/>,
    /// <see cref="IGameManageSectionExtension"/>), so they fit the one page whichever source the game has; they're
    /// built when their tab is first shown for a game, and left out when the game has no record yet.
    /// </summary>
    private void BuildExtensions()
    {
        if (_model is not { Game.HasRecord: true } model || App.Services is not { } services)
            return;

        var id = model.Game.Id;

        if (_built == id && model.Tab != DetailTab.Overview)
        {
            // Rebuild only when the game changed
            if (model.Tab == DetailTab.Achievements && AchievementsHost.Content != null || model.Tab == DetailTab.Saves && SavesHost.Content != null || model.Tab == DetailTab.Files && InfoHost.Content != null)
                return;
        }

        if (_built != id)
        {
            _built = id;
            AchievementsHost.Content = null;
            SavesHost.Content = null;
            InfoHost.Content = null;
        }

        switch (model.Tab)
        {
            case DetailTab.Achievements:
                AchievementsHost.Content = Stack(services.GetServices<IGameDetailTabExtension>().Where(t => t.Header.Contains("Achievement", StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Order).Select(t => t.BuildContent(id)));
                break;

            case DetailTab.Saves:
                SavesHost.Content = Stack(services.GetServices<IGameManageSectionExtension>().OrderBy(s => s.Order).Select(s => Section(s.Title, s.BuildContent(id))));
                break;

            case DetailTab.Files:
                InfoHost.Content = Stack(services.GetServices<IGameDetailTabExtension>().Where(t => !t.Header.Contains("Achievement", StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Order).Select(t => t.BuildContent(id)));
                break;
        }
    }

    private static Control Section(string title, Control content)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Classes = { "Kicker" } });
        panel.Children.Add(content);
        return panel;
    }

    private static Control Stack(System.Collections.Generic.IEnumerable<Control> controls)
    {
        var panel = new StackPanel { Spacing = 16 };

        foreach (var control in controls)
            panel.Children.Add(control);

        return panel;
    }
}
