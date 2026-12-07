namespace LANCommander.Launcher.Custom;

/// <summary>
/// Lapis's user-facing names and the identifiers that keep it apart from a stock LANCommander launcher
/// on the same machine. Upstream files reference these through <c>// CUSTOM:</c> hooks; constants so
/// they can stand in for upstream <c>const</c> fields.
/// </summary>
public static class LapisBrand
{
    /// <summary>The product name shown to players.</summary>
    public const string Name = "Lapis";

    /// <summary>The main window's title (taskbar, Alt+Tab).</summary>
    public const string WindowTitle = Name;

    /// <summary>
    /// The tray icon's tooltip. Avalonia names the Win32 tray menu window after it
    /// (<c>AvaloniaTrayPopupRoot_Lapis</c>), which Custom/Theme/LapisStyles.axaml styles.
    /// </summary>
    public const string TrayToolTip = Name;

    /// <summary>Windows taskbar grouping and toast identity; distinct from stock's <c>LANCommander.Launcher</c>.</summary>
    public const string AppUserModelId = "Lapis.Launcher";

    /// <summary>The Linux desktop file id the taskbar progress is reported against.</summary>
    public const string DesktopFileId = "lapis";

    /// <summary>Name for the lancommander:// handler in the registry and the Linux desktop entry.</summary>
    public const string ProtocolHandlerName = "Lapis";

    // Stock LANCommander uses "lancommander-launcher"; sharing them would let either launcher swallow
    // the other's start and surface the wrong window
    public const string InstancePipeName = "lapis-launcher";
    public const string InstanceMutexName = "lapis-launcher-singleton";

    /// <summary>The per-user data folder: %LocalAppData%\Lapis, ~/.local/share/Lapis.</summary>
    public const string DataDirectoryName = "Lapis";

    public const string WindowIconUri = "avares://LANCommander.Launcher/Custom/Assets/lapis.ico";
}
