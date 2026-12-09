using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LANCommander.Launcher.ViewModels;
using LANCommander.Launcher.Views;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

public partial class DeveloperOptionsView : UserControl
{
    private DeveloperOptionsViewModel? _viewModel;
    private SettingsView? _page;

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

    /// <summary>
    /// On the settings page, hides upstream's Debug card (the <c>DebugSection</c> hook) and shows its settings
    /// here instead, bound to the page's own view model, so they save exactly as before.
    /// </summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (this.FindAncestorOfType<SettingsView>() is not { } page || page == _page)
            return;

        _page = page;
        page.DataContextChanged += (_, _) => TakeDebugSection(page);
        TakeDebugSection(page);
    }

    private void TakeDebugSection(SettingsView page)
    {
        if (page.DataContext is not SettingsViewModel settings)
            return;

        TroubleshootingPanel.DataContext = settings;
        TroubleshootingPanel.IsVisible = true;

        if (page.FindControl<Border>("DebugSection") is { } debug)
            debug.IsVisible = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_viewModel != null)
            _viewModel.LinesAdded -= OnLinesAdded;

        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>Settings → Troubleshooting &amp; Developer, through the settings page extension point; last on the page.</summary>
public sealed class DeveloperOptionsSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Troubleshooting & Developer";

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
