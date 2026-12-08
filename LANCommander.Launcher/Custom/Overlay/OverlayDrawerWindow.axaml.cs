using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LANCommander.Launcher.Custom.Overlay.Input;

namespace LANCommander.Launcher.Custom.Overlay;

public partial class OverlayDrawerWindow : Window
{
    private readonly Screen? _screen;

    public OverlayDrawerWindow()
    {
        InitializeComponent();
    }

    /// <param name="screen">The display the game is on; the overlay covers it.</param>
    /// <param name="hotkey">The shortcut, for the footer's hint.</param>
    public OverlayDrawerWindow(OverlayDrawerViewModel viewModel, Screen? screen, string hotkey) : this()
    {
        DataContext = viewModel;
        _screen = screen;
        HotkeyHint.Text = hotkey;

        Backdrop.PointerPressed += (_, _) => viewModel.CloseCommand.Execute(null);
        KeyDown += OnKeyDown;
        Opened += OnOpened;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayDrawerViewModel.SelectedTab))
                Scroller.Offset = default;
        };
    }

    private OverlayDrawerViewModel? ViewModel => DataContext as OverlayDrawerViewModel;

    private void OnOpened(object? sender, EventArgs e)
    {
        var screen = _screen ?? Screens.Primary;

        if (screen != null)
        {
            Position = screen.Bounds.Position;
            Width = screen.Bounds.Width / screen.Scaling;
            Height = screen.Bounds.Height / screen.Scaling;
        }

        Activate();
        TakeForeground();
        Drawer.RenderTransform = TransformOperations.Parse("translateX(0px)");
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ViewModel?.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Applies a controller's navigation (the poll thread's events arrive here on the UI thread).</summary>
    public void Navigate(OverlayNavCommand command)
    {
        if (ViewModel is not { } vm)
            return;

        switch (command)
        {
            case OverlayNavCommand.PreviousTab:
                vm.PreviousTab();
                FocusFirst();
                return;
            case OverlayNavCommand.NextTab:
                vm.NextTab();
                FocusFirst();
                return;
            case OverlayNavCommand.ToggleSpoilers:
                vm.Achievements.ToggleSpoilers();
                return;
            case OverlayNavCommand.Back:
                if (FocusManager?.GetFocusedElement() is ComboBox { IsDropDownOpen: true } open)
                    open.IsDropDownOpen = false;
                else
                    vm.CloseCommand.Execute(null);
                return;
            case OverlayNavCommand.Activate:
                Activate(FocusManager?.GetFocusedElement() as Control);
                return;
            default:
                Move(command);
                return;
        }
    }

    private void Activate(Control? focused)
    {
        switch (focused)
        {
            case null:
                FocusFirst();
                break;
            case ToggleButton toggle:
                toggle.IsChecked = !(toggle.IsChecked ?? false);
                break;
            case ComboBox combo:
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                break;
            case Button { Command: { } command } button when command.CanExecute(button.CommandParameter):
                command.Execute(button.CommandParameter);
                break;
            case Button button:
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
        }
    }

    /// <summary>Moves focus to the nearest control in the direction pressed.</summary>
    private void Move(OverlayNavCommand direction)
    {
        var candidates = Drawer.GetVisualDescendants()
            .OfType<InputElement>()
            .Where(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c is Control and not ScrollViewer and not ItemsControl)
            .Cast<Control>()
            .ToList();

        if (FocusManager?.GetFocusedElement() is not Control current || !candidates.Contains(current))
        {
            FocusFirst();
            return;
        }

        if (BoundsOf(current) is not { } from)
            return;

        Control? best = null;
        var bestScore = double.MaxValue;

        foreach (var candidate in candidates)
        {
            if (candidate == current || BoundsOf(candidate) is not { } to)
                continue;

            if (Score(from, to, direction) is { } score && score < bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        if (best != null)
            FocusOn(best);
    }

    /// <summary>
    /// How far <paramref name="to"/> is from <paramref name="from"/> going <paramref name="direction"/>: the gap along
    /// it plus twice the sideways gap (none when they overlap); null when it isn't that way at all.
    /// </summary>
    internal static double? Score(Rect from, Rect to, OverlayNavCommand direction)
    {
        const double tolerance = 2;

        double along, sideways;

        switch (direction)
        {
            case OverlayNavCommand.Down when to.Top >= from.Bottom - tolerance || (to.Center.Y > from.Bottom && to.Top > from.Top):
                along = Math.Max(0, to.Top - from.Bottom);
                sideways = Gap(from.Left, from.Right, to.Left, to.Right);
                break;
            case OverlayNavCommand.Up when to.Bottom <= from.Top + tolerance || (to.Center.Y < from.Top && to.Bottom < from.Bottom):
                along = Math.Max(0, from.Top - to.Bottom);
                sideways = Gap(from.Left, from.Right, to.Left, to.Right);
                break;
            case OverlayNavCommand.Right when to.Left >= from.Right - tolerance:
                along = Math.Max(0, to.Left - from.Right);
                sideways = Gap(from.Top, from.Bottom, to.Top, to.Bottom);
                break;
            case OverlayNavCommand.Left when to.Right <= from.Left + tolerance:
                along = Math.Max(0, from.Left - to.Right);
                sideways = Gap(from.Top, from.Bottom, to.Top, to.Bottom);
                break;
            default:
                return null;
        }

        // Left and right stay on their row
        if (direction is OverlayNavCommand.Left or OverlayNavCommand.Right && sideways > 0)
            return null;

        return along + 2 * sideways;
    }

    private static double Gap(double aStart, double aEnd, double bStart, double bEnd)
        => bEnd < aStart ? aStart - bEnd : bStart > aEnd ? bStart - aEnd : 0;

    private Rect? BoundsOf(Control control)
        => control.TranslatePoint(default, Drawer) is { } origin ? new Rect(origin, control.Bounds.Size) : null;

    /// <summary>Focuses the first control of the open tab, else the first in the drawer.</summary>
    private void FocusFirst()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var first = Scroller.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c is not ScrollViewer and not ItemsControl);

            if (first != null)
                FocusOn(first);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private static void FocusOn(Control control)
    {
        control.Focus(NavigationMethod.Directional);
        control.BringIntoView();
    }

    /// <summary>
    /// Windows won't let a background process take the foreground from a game, so <see cref="Window.Activate"/>
    /// alone leaves the keyboard with the game. Joining the game's input queue for a moment lets it through.
    /// </summary>
    private void TakeForeground()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
            return;

        var foreground = GetForegroundWindow();

        if (foreground == handle)
            return;

        var foregroundThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var ownThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != ownThread && AttachThreadInput(ownThread, foregroundThread, true);

        try
        {
            SetForegroundWindow(handle);
            BringWindowToTop(handle);
        }
        finally
        {
            if (attached)
                AttachThreadInput(ownThread, foregroundThread, false);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);

    /// <summary>Opened from a controller: show the focus ring on the first control at once.</summary>
    public void FocusForController() => FocusFirst();
}
