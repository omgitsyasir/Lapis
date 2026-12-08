using System;
using System.Collections.Generic;

namespace LANCommander.Launcher.Custom.Overlay.Input;

/// <summary>Controller buttons, numbered as XInput's <c>XINPUT_GAMEPAD_*</c> (Guide is the undocumented 0x0400).</summary>
[Flags]
public enum PadButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    Guide = 0x0400,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,

    /// <summary>LB + RB + Back: opens the overlay where there's no Guide button (or a stream eats it).</summary>
    Chord = LeftShoulder | RightShoulder | Back,
}

/// <summary>One controller at one moment. Sticks run -1..1, up and right positive.</summary>
public readonly record struct PadState(int Index, string Name, PadButtons Buttons, float LeftX, float LeftY);

/// <summary>What a controller asks of the open overlay drawer.</summary>
public enum OverlayNavCommand
{
    Up,
    Down,
    Left,
    Right,
    Activate,
    Back,
    PreviousTab,
    NextTab,
    ToggleSpoilers,
}

/// <summary>
/// Whether a controller asked to toggle the overlay: the Guide button going down, or LB + RB + Back becoming
/// held together (once, until one of them is let go). One per controller.
/// </summary>
public sealed class ChordDetector
{
    private PadButtons _previous;

    public bool Update(PadButtons buttons, bool guideEnabled = true, bool chordEnabled = true)
    {
        var pressed = buttons & ~_previous;
        var chordNow = (buttons & PadButtons.Chord) == PadButtons.Chord;
        var chordBefore = (_previous & PadButtons.Chord) == PadButtons.Chord;

        _previous = buttons;

        return (guideEnabled && pressed.HasFlag(PadButtons.Guide))
            || (chordEnabled && chordNow && !chordBefore);
    }

    /// <summary>Treats <paramref name="buttons"/> as already held, so nothing fires until they're let go.</summary>
    public void Reset(PadButtons buttons) => _previous = buttons;
}

/// <summary>
/// Turns a controller's state into drawer navigation: D-pad and left stick move focus (repeating while held,
/// after <see cref="RepeatDelay"/>, every <see cref="RepeatInterval"/>), A activates, B goes back, Y toggles
/// spoilers. LB and RB switch tabs when let go, and only if neither the other shoulder nor Back was pressed
/// meanwhile, so the LB + RB + Back chord that closes the drawer doesn't also flip tabs.
/// </summary>
public sealed class PadNavigator
{
    public static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(120);
    public const float StickThreshold = 0.5f;

    private PadButtons _previous;
    private OverlayNavCommand? _held;
    private DateTime _heldSince;
    private DateTime _lastRepeat;
    private bool _leftSpoiled;
    private bool _rightSpoiled;

    /// <summary>Treats <paramref name="buttons"/> as already held: nothing they do fires until they're let go.</summary>
    public void Reset(PadButtons buttons)
    {
        _previous = buttons;
        _held = null;
        _leftSpoiled = buttons.HasFlag(PadButtons.LeftShoulder);
        _rightSpoiled = buttons.HasFlag(PadButtons.RightShoulder);
    }

    public List<OverlayNavCommand> Update(PadButtons buttons, float leftX, float leftY, DateTime now)
    {
        var commands = new List<OverlayNavCommand>();
        var pressed = buttons & ~_previous;
        var released = _previous & ~buttons;

        if (pressed.HasFlag(PadButtons.A)) commands.Add(OverlayNavCommand.Activate);
        if (pressed.HasFlag(PadButtons.B)) commands.Add(OverlayNavCommand.Back);
        if (pressed.HasFlag(PadButtons.Y)) commands.Add(OverlayNavCommand.ToggleSpoilers);

        // Shoulders: a press starts clean unless the other shoulder or Back is already down
        if (pressed.HasFlag(PadButtons.LeftShoulder))
            _leftSpoiled = (buttons & (PadButtons.RightShoulder | PadButtons.Back)) != 0;

        if (pressed.HasFlag(PadButtons.RightShoulder))
            _rightSpoiled = (buttons & (PadButtons.LeftShoulder | PadButtons.Back)) != 0;

        if (buttons.HasFlag(PadButtons.LeftShoulder) && (buttons & (PadButtons.RightShoulder | PadButtons.Back)) != 0)
            _leftSpoiled = true;

        if (buttons.HasFlag(PadButtons.RightShoulder) && (buttons & (PadButtons.LeftShoulder | PadButtons.Back)) != 0)
            _rightSpoiled = true;

        if (released.HasFlag(PadButtons.LeftShoulder) && !_leftSpoiled) commands.Add(OverlayNavCommand.PreviousTab);
        if (released.HasFlag(PadButtons.RightShoulder) && !_rightSpoiled) commands.Add(OverlayNavCommand.NextTab);

        // Direction: D-pad first, else the stick's stronger axis past the threshold
        OverlayNavCommand? direction =
            buttons.HasFlag(PadButtons.DPadUp) ? OverlayNavCommand.Up
            : buttons.HasFlag(PadButtons.DPadDown) ? OverlayNavCommand.Down
            : buttons.HasFlag(PadButtons.DPadLeft) ? OverlayNavCommand.Left
            : buttons.HasFlag(PadButtons.DPadRight) ? OverlayNavCommand.Right
            : Math.Abs(leftY) >= Math.Abs(leftX) && Math.Abs(leftY) >= StickThreshold ? (leftY > 0 ? OverlayNavCommand.Up : OverlayNavCommand.Down)
            : Math.Abs(leftX) >= StickThreshold ? (leftX > 0 ? OverlayNavCommand.Right : OverlayNavCommand.Left)
            : null;

        if (direction != _held)
        {
            _held = direction;
            _heldSince = _lastRepeat = now;

            if (direction is { } first)
                commands.Add(first);
        }
        else if (direction is { } repeat && now - _heldSince >= RepeatDelay && now - _lastRepeat >= RepeatInterval)
        {
            _lastRepeat = now;
            commands.Add(repeat);
        }

        _previous = buttons;
        return commands;
    }
}
