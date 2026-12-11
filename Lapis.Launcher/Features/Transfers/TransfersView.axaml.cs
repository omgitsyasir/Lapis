using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Lapis.Launcher.Features.Transfers;

public partial class TransfersView : UserControl
{
    public TransfersView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is TransfersViewModel model)
        {
            model.PickFolder = PickFolderAsync;
            _ = model.LoadAsync();
        }
    }

    /// <summary>The OS folder picker an incoming offer's Choose Folder uses.</summary>
    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should the game go?", AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
