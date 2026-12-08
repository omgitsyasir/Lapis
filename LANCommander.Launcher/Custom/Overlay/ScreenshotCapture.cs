using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LANCommander.SDK;

namespace LANCommander.Launcher.Custom.Overlay;

/// <summary>
/// The overlay's own screenshot, for when no game process took <c>screenshot.trigger</c>: on Windows the game's
/// window (its on-screen bounds, copied from the screen, so the overlay must be hidden first), else the display
/// it's on; on Linux whichever of <c>grim</c>, <c>gnome-screenshot</c>, <c>spectacle</c>, <c>scrot</c> or
/// ImageMagick's <c>import</c> is installed. Saved as PNG under the data folder's <c>Screenshots/{game}</c>.
/// </summary>
public static class ScreenshotCapture
{
    /// <summary>Where a game's screenshots go.</summary>
    public static string FolderFor(Guid gameId) => AppPaths.GetConfigPath("Screenshots", gameId.ToString());

    /// <summary>Captures and saves; the file's path, else null.</summary>
    public static async Task<string?> CaptureAsync(Guid gameId, IntPtr gameWindow)
    {
        var folder = FolderFor(gameId);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");

        if (OperatingSystem.IsWindows())
            return await Task.Run(() => CaptureWindows(gameWindow, path)) ? path : null;

        if (OperatingSystem.IsLinux())
            return await CaptureLinuxAsync(path) ? path : null;

        return null;
    }

    private static bool CaptureWindows(IntPtr window, string path)
    {
        var rect = default(RECT);

        // DWM's bounds leave out the invisible resize border GetWindowRect counts
        var haveWindow = window != IntPtr.Zero && IsWindow(window) && !IsIconic(window)
            && (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out rect, Marshal.SizeOf<RECT>()) == 0 || GetWindowRect(window, out rect));

        if (!haveWindow || rect.Right - rect.Left < 16 || rect.Bottom - rect.Top < 16)
        {
            // The whole display under the cursor (or the primary)
            GetCursorPos(out var cursor);
            var monitor = MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };

            if (!GetMonitorInfo(monitor, ref info))
                return false;

            rect = info.Monitor;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);

        try
        {
            if (!BitBlt(memory, 0, 0, width, height, screen, rect.Left, rect.Top, 0x00CC0020 /* SRCCOPY */ | 0x40000000 /* CAPTUREBLT */))
                return false;

            var header = new BITMAPINFOHEADER
            {
                Size = Marshal.SizeOf<BITMAPINFOHEADER>(),
                Width = width,
                Height = -height, // top-down
                Planes = 1,
                BitCount = 32,
            };

            var pixels = new byte[width * height * 4];

            SelectObject(memory, old);

            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref header, 0) == 0)
                return false;

            // GDI leaves alpha at 0
            for (var i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;

            using var image = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

            using (var locked = image.Lock())
            {
                for (var row = 0; row < height; row++)
                    Marshal.Copy(pixels, row * width * 4, locked.Address + row * locked.RowBytes, width * 4);
            }

            image.Save(path);
            return true;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static async Task<bool> CaptureLinuxAsync(string path)
    {
        var tools = new (string File, string Arguments)[]
        {
            ("grim", $"\"{path}\""),
            ("gnome-screenshot", $"-f \"{path}\""),
            ("spectacle", $"-b -n -f -o \"{path}\""),
            ("scrot", $"\"{path}\""),
            ("import", $"-window root \"{path}\""),
        };

        foreach (var (file, arguments) in tools)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(file, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                });

                if (process == null)
                    continue;

                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

                if (process.ExitCode == 0 && File.Exists(path))
                    return true;
            }
            catch
            {
                // Not installed, or it failed: try the next
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
