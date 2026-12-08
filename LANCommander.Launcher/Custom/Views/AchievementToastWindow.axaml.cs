using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using LANCommander.Launcher.Custom.Achievements;
using LANCommander.Launcher.Custom.Overlay;

namespace LANCommander.Launcher.Custom.Views;

public partial class AchievementToastWindow : Window
{
    private const int ScreenMargin = 24;

    public AchievementToastWindow()
    {
        InitializeComponent();
    }

    public AchievementToastWindow(AchievementToast toast) : this()
    {
        TitleText.Text = toast.Title;
        DescriptionText.Text = toast.Description;
        DescriptionText.IsVisible = !string.IsNullOrWhiteSpace(toast.Description);

        if (toast.Kind == AchievementToastKind.Milestone)
        {
            KickerText.Text = toast.MilestonePercent > 0 ? $"MILESTONE · {toast.MilestonePercent}%" : "ACHIEVEMENT PROGRESS";
            ProgressRow.IsVisible = toast.Max > 0;
            ProgressBar.Value = toast.ProgressPercent;
            ProgressText.Text = $"{toast.Current:N0} / {toast.Max:N0}";
            DescriptionText.MaxLines = 1;
        }

        if (toast.Kicker != null)
            KickerText.Text = toast.Kicker;

        if (toast.IconPath != null && File.Exists(toast.IconPath))
        {
            try
            {
                using var stream = File.OpenRead(toast.IconPath);
                IconImage.Source = new Bitmap(stream);
                FallbackIcon.IsVisible = false;
            }
            catch (Exception)
            {
                // Not an image Avalonia can read; the trophy stays
            }
        }
    }

    /// <summary>Shows the toast in <paramref name="corner"/>, slides and fades it in, out after <paramref name="duration"/>, and closes it.</summary>
    public async Task PresentAsync(TimeSpan duration, ToastCorner corner = ToastCorner.BottomRight)
    {
        var fromLeft = corner == ToastCorner.BottomLeft;
        Card.RenderTransform = TransformOperations.Parse(fromLeft ? "translateX(-48px)" : "translateX(48px)");

        Show();
        MakeClickThrough();
        Place(corner);

        Opacity = 1;
        Card.RenderTransform = TransformOperations.Parse("translateX(0px)");
        await Task.Delay(duration - TimeSpan.FromMilliseconds(250));
        Opacity = 0;
        Card.RenderTransform = TransformOperations.Parse(fromLeft ? "translateX(-24px)" : "translateX(24px)");
        await Task.Delay(300);

        Close();
        (IconImage.Source as IDisposable)?.Dispose();
    }

    /// <summary>A corner of the working area of the display the player is on.</summary>
    private void Place(ToastCorner corner)
    {
        var screen = ActiveScreen();

        if (screen == null)
            return;

        var scaling = screen.Scaling;
        var area = screen.WorkingArea;
        var size = ClientSize;

        // Measured size, in case the layout pass hasn't sized the window yet
        if (size.Width <= 1 || size.Height <= 1)
        {
            (Content as Control)?.Measure(Size.Infinity);
            size = (Content as Control)?.DesiredSize ?? new Size(340, 80);
        }

        var margin = (int)(ScreenMargin * scaling);
        var width = (int)Math.Ceiling(size.Width * scaling);
        var height = (int)Math.Ceiling(size.Height * scaling);

        Position = new PixelPoint(
            corner == ToastCorner.BottomLeft ? area.X + margin : area.Right - width - margin,
            corner == ToastCorner.TopRight ? area.Y + margin : area.Bottom - height - margin);
    }

    /// <summary>The display holding the foreground window (the game), else the one under the pointer, else the primary.</summary>
    private Screen? ActiveScreen()
    {
        if (OperatingSystem.IsWindows())
        {
            var foreground = Native.GetForegroundWindow();

            if (foreground != IntPtr.Zero && Native.GetWindowRect(foreground, out var rect))
            {
                var center = new PixelPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);

                if (Screens.ScreenFromPoint(center) is { } fromForeground)
                    return fromForeground;
            }

            if (Native.GetCursorPos(out var cursor) && Screens.ScreenFromPoint(new PixelPoint(cursor.X, cursor.Y)) is { } fromCursor)
                return fromCursor;
        }

        return Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
    }

    /// <summary>
    /// Passes mouse input through to whatever is underneath, and keeps the window from ever activating.
    /// Windows only; elsewhere the window still never takes focus (<see cref="Window.ShowActivated"/>).
    /// </summary>
    private void MakeClickThrough()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
            return;

        var style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, new IntPtr(style));
    }

    private static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TRANSPARENT = 0x00000020;
        public const long WS_EX_TOOLWINDOW = 0x00000080;
        public const long WS_EX_LAYERED = 0x00080000;
        public const long WS_EX_NOACTIVATE = 0x08000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    }
}
