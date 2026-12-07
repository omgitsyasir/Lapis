using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LANCommander.Launcher.Custom.Diagnostics;
using LANCommander.Launcher.Plugins.Extensions;

namespace LANCommander.Launcher.Custom.Integrations;

public partial class IntegrationsSettingsView : UserControl
{
    public IntegrationsSettingsView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is IntegrationsSettingsViewModel viewModel)
            viewModel.PickDiagnosticsTarget = PickDiagnosticsTargetAsync;
    }

    /// <summary>The window's save dialog, or <c>null</c> when cancelled. Without a window the bundle goes to the data folder.</summary>
    private async Task<(Stream Stream, string Name)?> PickDiagnosticsTargetAsync(string suggestedName)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            Directory.CreateDirectory(DiagnosticsBundle.DefaultDirectory);

            var path = Path.Combine(DiagnosticsBundle.DefaultDirectory, suggestedName);

            return (File.Create(path), path);
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Diagnostics Bundle",
            SuggestedFileName = suggestedName,
            DefaultExtension = "zip",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Zip archive") { Patterns = ["*.zip"] }],
        });

        if (file == null)
            return null;

        return (await file.OpenWriteAsync(), file.Name);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as IDisposable)?.Dispose();
    }
}

/// <summary>Settings → Integrations, through the settings page extension point.</summary>
public sealed class IntegrationsSettingsExtension(IServiceProvider services) : ISettingsPageExtension
{
    public string Title => "Integrations";

    public int Order => 0;

    public Control BuildContent() => new IntegrationsSettingsView
    {
        DataContext = new IntegrationsSettingsViewModel(services),
    };
}

public static class IntegrationsConverters
{
    public static readonly IValueConverter ResultBrush = new FuncValueConverter<bool, IBrush?>(succeeded =>
        Application.Current?.TryFindResource(succeeded ? "SuccessTextBrush" : "ErrorTextBrush", out var brush) == true
            ? brush as IBrush
            : null);
}
