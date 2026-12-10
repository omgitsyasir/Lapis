using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Lapis.Launcher.ViewModels;

namespace Lapis.Launcher.Custom.Boot;

/// <summary>
/// "Back to Library" over upstream's sign-in and server selection screens once the library has been shown this
/// run (zero-gate boot), hooked in <c>MainWindow.axaml</c>. Hidden when Lapis isn't running.
/// </summary>
public sealed class GateBackButton : Button
{
    private LapisBoot? _boot;
    private MainWindowViewModel? _main;

    protected override Type StyleKeyOverride => typeof(Button);

    public GateBackButton()
    {
        Content = "← Back to Library";
        Classes.Add("Secondary");
        Padding = new Thickness(12, 6);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(16, 48, 0, 0);
        IsVisible = false;
        Click += (_, _) => _boot?.BackToLibrary();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _boot = LapisBoot.Current;

        if (_boot != null)
            _boot.Changed += Refresh;

        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_boot != null)
            _boot.Changed -= Refresh;

        _boot = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _main = DataContext as MainWindowViewModel;
        Refresh();
    }

    private void Refresh()
    {
        IsVisible = _boot is { LibraryShown: true }
                    && _main is { } main
                    && (main.CurrentView == main.LoginViewModel || main.CurrentView == main.ServerSelectionViewModel);
    }
}
