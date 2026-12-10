using Avalonia.Controls;

namespace Lapis.Launcher.Custom.Views;

public partial class AchievementsSummaryView : AchievementsHost
{
    public AchievementsSummaryView()
    {
        InitializeComponent();
        IsVisible = false;
    }

    protected override bool HideWhenEmpty => true;

    protected override Control Root => RootBorder;
}
