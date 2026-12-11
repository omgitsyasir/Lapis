using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Lapis.Launcher.Custom.Discover;

public partial class DiscoverDetailView : UserControl
{
    private DiscoverDetailViewModel? _model;

    public DiscoverDetailView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _model?.Attach();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model?.Detach();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_model != null)
        {
            _model.Detach();
            _model.Sources.CollectionChanged -= OnSourcesChanged;
            _model.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as DiscoverDetailViewModel;

        if (_model != null)
        {
            _model.Sources.CollectionChanged += OnSourcesChanged;
            _model.PropertyChanged += OnModelChanged;

            if (Avalonia.VisualTree.VisualExtensions.GetVisualRoot(this) != null)
                _model.Attach();
        }

        BuildSourceMenu();
    }

    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildSourceMenu();

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiscoverDetailViewModel.SelectedSource))
            BuildSourceMenu();
    }

    /// <summary>The Source button's menu: Steam and each external tool, the chosen one checked.</summary>
    private void BuildSourceMenu()
    {
        if (_model == null)
        {
            SourceButton.Flyout = null;
            return;
        }

        var menu = new MenuFlyout();

        foreach (var source in _model.Sources)
            menu.Items.Add(new MenuItem
            {
                Header = source.Tool == null ? "Steam (steam://install)" : source.Label,
                Command = _model.SelectSourceCommand,
                CommandParameter = source,
                Icon = source == _model.SelectedSource ? new TextBlock { Text = "✓" } : null,
            });

        SourceButton.Flyout = menu;
    }
}

public static class DiscoverConverters
{
    /// <summary>Supported features full strength, the rest dimmed.</summary>
    public static readonly IValueConverter SupportedOpacity = new FuncValueConverter<bool, double>(supported => supported ? 1.0 : 0.45);
}
