using Avalonia.Controls;

namespace LANCommander.Launcher.Custom.Views;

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
