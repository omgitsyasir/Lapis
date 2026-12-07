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

    /// <summary>Name for the link handler in the registry and the Linux desktop entry.</summary>
    public const string ProtocolHandlerName = "Lapis";

    /// <summary>
    /// The link scheme Lapis registers with the OS (<c>lapis://game/{id}/play</c>). Stock LANCommander keeps
    /// <c>lancommander://</c>, so each launcher opens its own links.
    /// </summary>
    public const string ProtocolScheme = "lapis";

    /// <summary>Stock's scheme: not registered by Lapis, but still opened when handed to it directly.</summary>
    public const string LegacyProtocolScheme = "lancommander";

    /// <summary>The Linux link-handler entry; stock writes lancommander-url-handler.desktop.</summary>
    public const string LinuxUrlHandlerDesktopFile = "lapis-url-handler.desktop";

    // Stock LANCommander uses "lancommander-launcher"; sharing them would let either launcher swallow
    // the other's start and surface the wrong window
    public const string InstancePipeName = "lapis-launcher";
    public const string InstanceMutexName = "lapis-launcher-singleton";

    /// <summary>The per-user data folder: %LocalAppData%\Lapis, ~/.local/share/Lapis.</summary>
    public const string DataDirectoryName = "Lapis";

    public const string WindowIconUri = "avares://LANCommander.Launcher/Custom/Assets/lapis.ico";
}
