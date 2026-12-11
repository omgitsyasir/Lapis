using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Lapis.Launcher.Custom.Achievements;
using Lapis.Launcher.Custom.Bridges;
using Lapis.Launcher.Custom.Developer;
using Lapis.Launcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Views;

/// <summary>
/// Base for the game page's achievement views. They sit inside <c>GameDetailView</c> and take its
/// the game page as their DataContext, following its <c>Id</c> as the page moves
/// between games; their inner <see cref="Root"/> gets an <see cref="AchievementsViewModel"/>. In fixtures,
/// which don't register Lapis services, there's no <see cref="AchievementService"/> and the views stay hidden.
/// </summary>
public abstract class AchievementsHost : UserControl
{
    private AchievementsViewModel? _viewModel;
    private Features.GameDetail.GameDetailPageViewModel? _detail;

    /// <summary>The game to show while no the game page is the DataContext.</summary>
    public Guid FallbackGameId { get; set; }

    protected abstract Control Root { get; }

    /// <summary>Collapse the whole control (not just its content) while there are no achievements, so it takes no spacing.</summary>
    protected virtual bool HideWhenEmpty => false;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (VisualRoot != null)
            Rebind();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Rebind();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Release();
    }

    private void Rebind()
    {
        var detail = DataContext as Features.GameDetail.GameDetailPageViewModel;

        if (detail != _detail)
        {
            if (_detail != null)
                _detail.PropertyChanged -= OnDetailChanged;

            _detail = detail;

            if (_detail != null)
                _detail.PropertyChanged += OnDetailChanged;
        }

        var service = App.Services?.GetService<AchievementService>();

        if (_viewModel == null)
        {
            _viewModel = new AchievementsViewModel(service, App.Services?.GetService<BridgeScanner>(), App.Services?.GetService<LapisDeveloperOptions>(),
                App.Services?.GetService<BridgeRuntime>());
            _viewModel.PropertyChanged += OnViewModelChanged;
            Root.DataContext = _viewModel;
        }

        Load();
    }

    private void OnDetailChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Features.GameDetail.GameDetailPageViewModel.Game))
            Load();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (HideWhenEmpty && e.PropertyName == nameof(AchievementsViewModel.HasAchievements))
            IsVisible = _viewModel?.HasAchievements == true;
    }

    private void Load()
    {
        var gameId = _detail?.Game.Id is { } id && id != Guid.Empty ? id : FallbackGameId;

        if (_viewModel != null && (gameId != _viewModel.GameId || !_viewModel.HasAchievements))
            _ = _viewModel.LoadAsync(gameId);
    }

    private void Release()
    {
        if (_detail != null)
            _detail.PropertyChanged -= OnDetailChanged;

        _detail = null;

        if (_viewModel != null)
            _viewModel.PropertyChanged -= OnViewModelChanged;

        _viewModel?.Dispose();
        _viewModel = null;
        Root.DataContext = null;
    }
}
