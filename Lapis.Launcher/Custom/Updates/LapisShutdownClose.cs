using Avalonia.Controls;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>
/// Which main-window closes really close the launcher instead of hiding it to the tray. Upstream's
/// <c>MainWindow</c> cancels every close, including Windows' own requests (log off, shut down, and Restart
/// Manager, which the installer uses to close a running launcher before an upgrade), so those failed: an
/// upgrade gave up with "Setup was unable to automatically close all applications". Hooked (<c>CUSTOM:</c>)
/// in <c>MainWindow</c>'s Closing handler.
/// </summary>
public static class LapisShutdownClose
{
    /// <summary>True when the OS or the application lifetime is ending the app, not the player closing the window.</summary>
    public static bool Allows(WindowClosingEventArgs e)
        => e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown;
}
