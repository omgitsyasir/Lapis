using System;
using System.IO;
using System.Runtime.InteropServices;
using LANCommander.SDK;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// Pins the launcher's data root (settings, SQLite database, media, caches, logs, plugins: everything
/// <see cref="AppPaths"/> resolves) to a per-user Lapis folder, so Lapis and a stock LANCommander
/// launcher never share config or database files.
/// </summary>
/// <remarks>
/// Stock resolves to a <c>Data</c> folder under the working directory when that's writable, else under
/// %LocalAppData%\{Company}\{Product}. The <see cref="AppPaths.DataDirectoryEnvironmentVariable"/>
/// override still wins, and the headless <c>--DataDirectory</c> argument is applied after this.
/// Bundled binaries (<c>Data\Libraries\</c>) are resolved from the executable's folder, not from here.
/// </remarks>
public static class LapisPaths
{
    /// <summary>
    /// %LocalAppData%\Lapis on Windows, $XDG_DATA_HOME/Lapis (~/.local/share/Lapis) on Linux and SteamOS,
    /// ~/Library/Application Support/Lapis on macOS.
    /// </summary>
    public static string GetDataDirectory()
    {
        string root;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        else
        {
            root = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return Path.Combine(root, LapisBrand.DataDirectoryName);
    }

    /// <summary>Call before anything reads <see cref="AppPaths.GetConfigDirectory"/>; it caches the first answer.</summary>
    public static void UseLapisDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.DataDirectoryEnvironmentVariable)))
            return;

        AppPaths.UseConfigDirectory(GetDataDirectory());
    }
}
