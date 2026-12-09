using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using LANCommander.Launcher.Plugins.Extensions;
using LANCommander.Launcher.ViewModels;

namespace LANCommander.Launcher.Custom.GameInfo;

/// <summary>
/// The Info tab. Sits inside <c>GameDetailView</c> with its <see cref="GameDetailViewModel"/> as DataContext and
/// follows its <c>Id</c> as the page moves between games; reloads each time it's shown.
/// </summary>
public partial class GameInfoTabView : UserControl
{
    private readonly GameInfoViewModel _viewModel = new(App.Services);
    private GameDetailViewModel? _detail;
    private Guid _shown;

    public GameInfoTabView()
    {
        InitializeComponent();
        RootPanel.DataContext = _viewModel;
    }

    /// <summary>The game to show while no <see cref="GameDetailViewModel"/> is the DataContext.</summary>
    public Guid FallbackGameId { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow();
        Load(force: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_detail != null)
            _detail.PropertyChanged -= OnDetailChanged;

        _detail = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (VisualRoot != null)
        {
            Follow();
            Load(force: false);
        }
    }

    private void Follow()
    {
        var detail = DataContext as GameDetailViewModel;

        if (detail == _detail)
            return;

        if (_detail != null)
            _detail.PropertyChanged -= OnDetailChanged;

        _detail = detail;

        if (_detail != null)
            _detail.PropertyChanged += OnDetailChanged;
    }

    private void OnDetailChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameDetailViewModel.Id))
            Load(force: false);
    }

    private void Load(bool force)
    {
        var id = _detail?.Id is { } detailId && detailId != Guid.Empty ? detailId : FallbackGameId;

        if (!force && id == _shown)
            return;

        _shown = id;
        _ = _viewModel.LoadAsync(id);
    }
}

/// <summary>Game page → Info, after Achievements.</summary>
public sealed class GameInfoTabExtension : IGameDetailTabExtension
{
    public string Header => "Info";

    public int Order => 1;

    public Control BuildContent(Guid gameId) => new GameInfoTabView { FallbackGameId = gameId };
}
