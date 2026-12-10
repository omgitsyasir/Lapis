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
            DataContext = new ExternalToolRunsViewModel(runner);
    }
}

/// <summary>The runs panel: the runner's runs, and clearing the finished ones.</summary>
public sealed partial class ExternalToolRunsViewModel : ObservableObject
{
    private readonly ExternalToolRunner _runner;

    public ExternalToolRunsViewModel(ExternalToolRunner runner)
    {
        _runner = runner;
        _runner.Runs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRuns));
    }

    public System.Collections.ObjectModel.ObservableCollection<ExternalToolRun> Runs => _runner.Runs;

    public bool HasRuns => _runner.Runs.Count > 0;

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var run in _runner.Runs.Where(r => !r.IsRunning).ToList())
            _runner.Runs.Remove(run);
    }
}
