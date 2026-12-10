using System;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom.Settings;
using Lapis.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Sources;

public partial class SourcesSettingsView : UserControl
{
    public SourcesSettingsView()
    {
        InitializeComponent();
    }
}

/// <summary>Settings → Sources → External Tools.</summary>
public sealed class SourcesSettingsExtension(IServiceProvider services) : ISettingsPageExtension, ILapisSettingsCategory
{
    public string Title => "External Tools";

    public int Order => 0;

    public string Category => LapisSettingsCategories.Sources;

    public Control BuildContent() => new SourcesSettingsView
    {
        DataContext = new SourcesSettingsViewModel(services.GetRequiredService<ExternalToolStore>()),
    };
}

/// <summary>The external tools card: a row per tool and one add/edit form, saved on Save.</summary>
public sealed partial class SourcesSettingsViewModel : ObservableObject
{
    private readonly ExternalToolStore _store;
    private ExternalTool? _editing;

    public ObservableCollection<ExternalToolRowViewModel> Tools { get; } = new();

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string? _editName;
    [ObservableProperty] private string? _editCommand;
    [ObservableProperty] private string? _editArguments;
    [ObservableProperty] private string? _editWorkingDirectory;
    [ObservableProperty] private bool _editEnabled = true;
    [ObservableProperty] private string? _editError;

    public SourcesSettingsViewModel(ExternalToolStore store)
    {
        _store = store;
        Reload();
    }

    public bool HasTools => Tools.Count > 0;

    public string EditorTitle => _editing == null ? "Add an external tool" : $"Edit {_editing.Name}";

    public string PlaceholderHelp => $"Placeholders: {string.Join(", ", ExternalToolArguments.Placeholders)}. {{installDir}} is the game's own folder in the default install folder (Settings → General & Storage); it's created before the tool runs. Quote anything that may hold spaces. The tool also gets them as LAPIS_APP_ID, LAPIS_TITLE, LAPIS_INSTALL_DIR and LAPIS_INSTALL_ROOT, and its output is read for percentages to show progress.";

    public void Reload()
    {
        Tools.Clear();

        foreach (var tool in _store.List())
            Tools.Add(new ExternalToolRowViewModel(this, tool));

        OnPropertyChanged(nameof(HasTools));
    }

    [RelayCommand]
    private void Add() => OpenEditor(null);

    [RelayCommand]
    private void Cancel()
    {
        IsEditing = false;
        _editing = null;
        EditError = null;
    }

    [RelayCommand]
    private void Save() => TrySave();

    public bool TrySave()
    {
        var tool = (_editing ?? new ExternalTool()) with
        {
            Name = EditName?.Trim() ?? "",
            Command = EditCommand?.Trim() ?? "",
            Arguments = EditArguments?.Trim() ?? "",
            WorkingDirectory = string.IsNullOrWhiteSpace(EditWorkingDirectory) ? null : EditWorkingDirectory.Trim(),
            Enabled = EditEnabled,
        };

        if (tool.Problem() is { } problem)
        {
            EditError = problem;
            return false;
        }

        _store.Save(tool);
        Cancel();
        Reload();
        return true;
    }

    internal void OpenEditor(ExternalTool? tool)
    {
        _editing = tool;
        EditName = tool?.Name ?? "";
        EditCommand = tool?.Command ?? "";
        EditArguments = tool?.Arguments ?? "";
        EditWorkingDirectory = tool?.WorkingDirectory ?? "";
        EditEnabled = tool?.Enabled ?? true;
        EditError = null;
        IsEditing = true;
        OnPropertyChanged(nameof(EditorTitle));
    }

    internal void Remove(ExternalTool tool)
    {
        _store.Remove(tool.Id);

        if (_editing?.Id == tool.Id)
            Cancel();

        Reload();
    }
}

public sealed partial class ExternalToolRowViewModel(SourcesSettingsViewModel owner, ExternalTool tool) : ObservableObject
{
    private DateTime _removeArmedAt;

    public ExternalTool Tool => tool;

    public string Name => tool.Name;

    public bool Enabled => tool.Enabled;

    public string Details => string.IsNullOrWhiteSpace(tool.Arguments) ? tool.Command : $"{tool.Command} {tool.Arguments}";

    public string? Problem => tool.Problem();

    [ObservableProperty]
    private string _removeLabel = "Remove";

    [RelayCommand]
    private void Edit() => owner.OpenEditor(tool);

    /// <summary>Two clicks within 5 s.</summary>
    [RelayCommand]
    private void Remove()
    {
        if (DateTime.UtcNow - _removeArmedAt > TimeSpan.FromSeconds(5))
        {
            _removeArmedAt = DateTime.UtcNow;
            RemoveLabel = "Remove?";
            return;
        }

        owner.Remove(tool);
    }
}
