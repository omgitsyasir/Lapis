using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace LANCommander.Launcher.Custom.Views;

public partial class AchievementsTabView : AchievementsHost
{
    public AchievementsTabView()
    {
        InitializeComponent();
    }

    protected override Control Root => RootPanel;
}

public static class AchievementConverters
{
    /// <summary>Locked achievements are dimmed, as on Steam.</summary>
    public static readonly IValueConverter RowOpacity = new FuncValueConverter<bool, double>(unlocked => unlocked ? 1.0 : 0.6);

    public static readonly IValueConverter PlaceholderIcon = new FuncValueConverter<bool, string>(secret => secret ? "EyeSlash" : "LockSimple");

    public static readonly IValueConverter SecretFontStyle = new FuncValueConverter<bool, FontStyle>(secret => secret ? FontStyle.Italic : FontStyle.Normal);
}
