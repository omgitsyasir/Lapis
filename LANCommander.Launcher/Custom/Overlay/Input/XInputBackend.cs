using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay.Input;

/// <summary>
/// Windows: controllers through XInput, loaded at run time. <c>XInputGetStateEx</c> (ordinal 100 of
/// <c>xinput1_4.dll</c>, else <c>xinput1_3.dll</c>) reports the Guide button (<c>0x0400</c>) that the documented
/// <c>XInputGetState</c> hides; without it, only the LB + RB + Back chord opens the overlay. A slot found empty is
/// asked again only every <see cref="EmptySlotRecheck"/>, since asking an empty slot is slow. The keyboard
/// is read with <c>GetAsyncKeyState</c>, which needs no focus and takes nothing from the game.
/// </summary>
public sealed unsafe class XInputBackend : IOverlayInputBackend
{
    private const int Slots = 4;
    private const uint ErrorSuccess = 0;
    private static readonly TimeSpan EmptySlotRecheck = TimeSpan.FromSeconds(1);

    private readonly delegate* unmanaged[Stdcall]<uint, XInputState*, uint> _getState;
    private readonly DateTime[] _emptySince = new DateTime[Slots];
    private readonly bool[] _empty = new bool[Slots];

    public XInputBackend(ILogger logger)
    {
        foreach (var name in new[] { "xinput1_4.dll", "xinput1_3.dll" })
        {
            if (!NativeLibrary.TryLoad(name, out var library))
                continue;

            var ex = GetProcAddress(library, (IntPtr)100);

            if (ex != IntPtr.Zero)
            {
                _getState = (delegate* unmanaged[Stdcall]<uint, XInputState*, uint>)ex;
                SupportsGuide = true;
                Description = $"XInput ({name}, XInputGetStateEx: Guide button)";
                return;
            }

            NativeLibrary.Free(library);
        }

        foreach (var name in new[] { "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll" })
        {
            if (NativeLibrary.TryLoad(name, out var library) && NativeLibrary.TryGetExport(library, "XInputGetState", out var plain))
            {
                _getState = (delegate* unmanaged[Stdcall]<uint, XInputState*, uint>)plain;
                Description = $"XInput ({name}, no Guide button: use LB + RB + Back)";
                logger.LogInformation("[Overlay] XInputGetStateEx isn't available; the Guide button won't open the overlay");
                return;
            }
        }

        Description = "keyboard only (no XInput)";
        logger.LogInformation("[Overlay] XInput isn't available; controllers won't open the overlay");
    }

    public string Description { get; }

    /// <summary>The loaded XInput reports the Guide button.</summary>
    public bool SupportsGuide { get; }

    public IReadOnlyList<PadState> PollPads()
    {
        var pads = new List<PadState>(Slots);

        if (_getState == null)
            return pads;

        var now = DateTime.UtcNow;

        for (uint slot = 0; slot < Slots; slot++)
        {
            if (_empty[slot] && now - _emptySince[slot] < EmptySlotRecheck)
                continue;

            XInputState state;

            if (_getState(slot, &state) != ErrorSuccess)
            {
                _empty[slot] = true;
                _emptySince[slot] = now;
                continue;
            }

            _empty[slot] = false;

            pads.Add(new PadState((int)slot, $"XInput controller {slot + 1}", (PadButtons)state.Buttons,
                Normalize(state.ThumbLX), Normalize(state.ThumbLY)));
        }

        return pads;
    }

    public bool IsHotkeyDown(OverlayHotkey hotkey)
    {
        var modifiers = HotkeyModifiers.None;

        if (Down(0x11)) modifiers |= HotkeyModifiers.Ctrl;
        if (Down(0x10)) modifiers |= HotkeyModifiers.Shift;
        if (Down(0x12)) modifiers |= HotkeyModifiers.Alt;
        if (Down(0x5B) || Down(0x5C)) modifiers |= HotkeyModifiers.Meta;

        return hotkey.Matches(modifiers, Down(hotkey.WindowsVirtualKey));
    }

    private static bool Down(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static float Normalize(short value) => Math.Clamp(value / 32767f, -1f, 1f);

    public void Dispose()
    {
        // XInput stays loaded for the process: unloading it under a running poll isn't worth the risk
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
