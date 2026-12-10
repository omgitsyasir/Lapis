using Avalonia.Controls;
using Lapis.Launcher.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Views.Packaging;

public partial class PackagingWizardView : UserControl
{
    public PackagingWizardView()
    {
        InitializeComponent();

        // Reuse the app-wide registry so each step view model resolves to its own view, the
        // same mechanism the shell uses for its pages.
        var registry = App.Services?.GetService<IViewRegistry>();

        if (registry != null)
            StepHost.DataTemplates.Add(registry.AsDataTemplate());
    }
}
