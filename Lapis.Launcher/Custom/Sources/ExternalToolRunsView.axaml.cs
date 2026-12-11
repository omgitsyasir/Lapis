using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Sources;

public partial class ExternalToolRunsView : UserControl
{
    public ExternalToolRunsView()
    {
        InitializeComponent();
        IsVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (DataContext is not ExternalToolRunsViewModel && App.Services?.GetService<ExternalToolRunner>() is { } runner)
            DataContext = new ExternalToolRunsViewModel(runner, App.Services);
    }
}

/// <summary>The runs panel: the runner's runs, and clearing the finished ones.</summary>
public sealed partial class ExternalToolRunsViewModel : ObservableObject
{
    private readonly ExternalToolRunner _runner;
    private readonly IServiceProvider? _services;

    public ExternalToolRunsViewModel(ExternalToolRunner runner, IServiceProvider? services = null)
    {
        _runner = runner;
        _services = services;
        _runner.Runs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRuns));
    }

    public System.Collections.ObjectModel.ObservableCollection<ExternalToolRun> Runs => _runner.Runs;

    public bool HasRuns => _runner.Runs.Count > 0;

    /// <summary>A finished run's game, opened on its page in My Library.</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task OpenGame(ExternalToolRun? run)
    {
        if (run != null && _services != null)
            await Library.RecordLibrary.OpenAsync(_services, Discover.DiscoverLibrary.CanonicalId(run.Context.AppId));
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var run in _runner.Runs.Where(r => !r.IsRunning).ToList())
            _runner.Runs.Remove(run);
    }
}
