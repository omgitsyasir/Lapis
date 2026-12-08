using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

public partial class DeveloperOptionsView : UserControl
{
    private DeveloperOptionsViewModel? _viewModel;

    public DeveloperOptionsView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel != null)
            _viewModel.LinesAdded -= OnLinesAdded;

        _viewModel = DataContext as DeveloperOptionsViewModel;

        if (_viewModel != null)
            _viewModel.LinesAdded += OnLinesAdded;
    }

    private void OnLinesAdded()
    {
        if (_viewModel is not { Follow: true } || _viewModel.Lines.Count == 0)
            return;

        var last = _viewModel.Lines[^1];

        Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(last), DispatcherPriority.Background);
    }

    private async void OnCopyLogs(object? sender, RoutedEventArgs e)
    {
        if (_viewModel == null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;

        try
        {
            await clipboard.SetTextAsync(_viewModel.GetText());
            _viewModel.StatusMessage = $"Copied {_viewModel.Lines.Count} lines.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = "Couldn't copy: " + ex.Message;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_viewModel != null)
            _viewModel.LinesAdded -= OnLinesAdded;

        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>Settings → Developer Options, through the settings page extension point; last on the page.</summary>
public sealed class DeveloperOptionsSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Developer Options";

    public int Order => 1000;

    public Control BuildContent() => new DeveloperOptionsView
    {
        DataContext = new DeveloperOptionsViewModel(services),
    };
}

public static class DeveloperConverters
{
    public static readonly IValueConverter LevelBrush = new FuncValueConverter<LogLevel, IBrush?>(level =>
    {
        var key = level switch
        {
            >= LogLevel.Error => "ErrorTextBrush",
            LogLevel.Warning => "WarningTextBrush",
            LogLevel.Debug or LogLevel.Trace => "TextSecondaryBrush",
            _ => "TextPrimaryBrush",
        };

        return Application.Current?.TryFindResource(key, out var brush) == true ? brush as IBrush : null;
    });
}
