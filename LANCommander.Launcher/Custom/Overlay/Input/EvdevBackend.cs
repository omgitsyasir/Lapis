using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Overlay.Input;

/// <summary>
/// Linux and SteamOS: controllers and keyboards straight from <c>/dev/input/event*</c>, opened non-blocking and
/// drained on every poll, so it works on X11, Wayland and in Gamescope alike. Controllers are the devices with
/// <c>BTN_SOUTH</c>; the Guide button is <c>BTN_MODE</c>, the D-pad <c>ABS_HAT0X/Y</c> or <c>BTN_DPAD_*</c>, the
/// left stick <c>ABS_X/Y</c> scaled by its <c>EVIOCGABS</c> range. Devices are looked for again every
/// <see cref="Rescan"/> for hot-plugging. Devices the user can't read (keyboards usually need the <c>input</c>
/// group; controllers are normally granted to the seat's user) are skipped, noted once.
/// </summary>
public sealed class EvdevBackend : IOverlayInputBackend
{
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(3);
    private const int EventSize = 24; // struct input_event on 64-bit: timeval (16), type, code, value

    private const ushort EV_KEY = 0x01, EV_ABS = 0x03;
    private const int ABS_X = 0x00, ABS_Y = 0x01, ABS_HAT0X = 0x10, ABS_HAT0Y = 0x11;
    private const int BTN_SOUTH = 0x130, KEY_TAB = 15, KEY_A = 30;

    private static readonly Dictionary<int, PadButtons> ButtonMap = new()
    {
        [0x130] = PadButtons.A,            // BTN_SOUTH
        [0x131] = PadButtons.B,            // BTN_EAST
        [0x133] = PadButtons.X,            // BTN_NORTH / BTN_X as xpad sends it
        [0x134] = PadButtons.Y,            // BTN_WEST / BTN_Y as xpad sends it
        [0x136] = PadButtons.LeftShoulder, // BTN_TL
        [0x137] = PadButtons.RightShoulder,// BTN_TR
        [0x13a] = PadButtons.Back,         // BTN_SELECT
        [0x13b] = PadButtons.Start,        // BTN_START
        [0x13c] = PadButtons.Guide,        // BTN_MODE
        [0x13d] = PadButtons.LeftThumb,    // BTN_THUMBL
        [0x13e] = PadButtons.RightThumb,   // BTN_THUMBR
        [0x220] = PadButtons.DPadUp,       // BTN_DPAD_UP
        [0x221] = PadButtons.DPadDown,
        [0x222] = PadButtons.DPadLeft,
        [0x223] = PadButtons.DPadRight,
    };

    private readonly ILogger _logger;
    private readonly Dictionary<string, Device> _devices = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unreadable = new(StringComparer.Ordinal);
    private readonly HashSet<int> _keysDown = new();
    private DateTime _lastScan = DateTime.MinValue;
    private bool _notedUnreadable;

    public EvdevBackend(ILogger logger)
    {
        _logger = logger;
        ScanDevices();
    }

    public string Description => $"evdev ({_devices.Values.Count(d => d.IsPad)} controllers, {_devices.Values.Count(d => d.IsKeyboard)} keyboards readable)";

    public IReadOnlyList<PadState> PollPads()
    {
        if (DateTime.UtcNow - _lastScan > Rescan)
            ScanDevices();

        foreach (var device in _devices.Values.ToList())
            Drain(device);

        return _devices.Values
            .Where(d => d.IsPad)
            .OrderBy(d => d.Order)
            .Select((d, i) => new PadState(i, d.Name, d.Buttons | d.HatButtons, d.LeftX, d.LeftY))
            .ToList();
    }

    public bool IsHotkeyDown(OverlayHotkey hotkey)
    {
        var modifiers = HotkeyModifiers.None;

        if (_keysDown.Contains(29) || _keysDown.Contains(97)) modifiers |= HotkeyModifiers.Ctrl;
        if (_keysDown.Contains(42) || _keysDown.Contains(54)) modifiers |= HotkeyModifiers.Shift;
        if (_keysDown.Contains(56) || _keysDown.Contains(100)) modifiers |= HotkeyModifiers.Alt;
        if (_keysDown.Contains(125) || _keysDown.Contains(126)) modifiers |= HotkeyModifiers.Meta;

        return hotkey.Matches(modifiers, _keysDown.Contains(hotkey.LinuxKeyCode));
    }

    private void ScanDevices()
    {
        _lastScan = DateTime.UtcNow;

        string[] paths;

        try
        {
            paths = Directory.GetFiles("/dev/input", "event*");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Overlay] /dev/input can't be listed");
            return;
        }

        foreach (var path in paths)
        {
            if (_devices.ContainsKey(path) || _unreadable.Contains(path))
                continue;

            var fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);

            if (fd < 0)
            {
                _unreadable.Add(path);

                if (!_notedUnreadable)
                {
                    _notedUnreadable = true;
                    _logger.LogInformation("[Overlay] Some input devices can't be read (e.g. {Path}); add the user to the 'input' group for the keyboard shortcut to work in games", path);
                }

                continue;
            }

            var device = Classify(fd, path);

            if (device == null)
            {
                close(fd);
                _unreadable.Add(path); // neither a controller nor a keyboard: never look again
                continue;
            }

            _devices[path] = device;
            _logger.LogDebug("[Overlay] Reading {Kind} {Name} at {Path}", device.IsPad ? "controller" : "keyboard", device.Name, path);
        }
    }

    private static Device? Classify(int fd, string path)
    {
        var keys = new byte[96]; // KEY_MAX (0x2ff) / 8 + 1

        if (ioctl(fd, Ioc(2, 0x20 + EV_KEY, keys.Length), keys) < 0)
            return null;

        bool Has(int code) => (keys[code / 8] & (1 << (code % 8))) != 0;

        var isPad = Has(BTN_SOUTH);
        var isKeyboard = Has(KEY_TAB) && Has(KEY_A);

        if (!isPad && !isKeyboard)
            return null;

        var nameBuffer = new byte[256];
        var name = ioctl(fd, Ioc(2, 0x06, nameBuffer.Length), nameBuffer) > 0
            ? Encoding.UTF8.GetString(nameBuffer).TrimEnd('\0')
            : Path.GetFileName(path);

        var device = new Device(fd, name, isPad, isKeyboard && !isPad, int.TryParse(Path.GetFileName(path)["event".Length..], out var n) ? n : 0);

        if (isPad)
        {
            device.RangeX = ReadRange(fd, ABS_X);
            device.RangeY = ReadRange(fd, ABS_Y);
        }

        return device;
    }

    private static (int Min, int Max) ReadRange(int fd, int axis)
    {
        var info = new int[6]; // struct input_absinfo: value, minimum, maximum, fuzz, flat, resolution

        return ioctl(fd, Ioc(2, 0x40 + axis, 24), info) >= 0 && info[2] > info[1] ? (info[1], info[2]) : (-32768, 32767);
    }

    private void Drain(Device device)
    {
        var buffer = new byte[EventSize * 64];

        while (true)
        {
            var read = (int)read_fd(device.Fd, buffer, (nint)buffer.Length);

            if (read <= 0)
            {
                // EAGAIN: nothing waiting. Anything else (ENODEV): unplugged
                if (read < 0 && Marshal.GetLastPInvokeError() is not (11 or 4))
                    Remove(device);

                return;
            }

            for (var offset = 0; offset + EventSize <= read; offset += EventSize)
            {
                var type = BitConverter.ToUInt16(buffer, offset + 16);
                var code = BitConverter.ToUInt16(buffer, offset + 18);
                var value = BitConverter.ToInt32(buffer, offset + 20);

                Apply(device, type, code, value);
            }
        }
    }

    private void Apply(Device device, ushort type, ushort code, int value)
    {
        if (type == EV_KEY)
        {
            if (device.IsKeyboard || !ButtonMap.ContainsKey(code))
            {
                // 1 down, 2 auto-repeat, 0 up
                if (value == 0) _keysDown.Remove(code);
                else _keysDown.Add(code);

                return;
            }

            if (value != 0) device.Buttons |= ButtonMap[code];
            else device.Buttons &= ~ButtonMap[code];
        }
        else if (type == EV_ABS && device.IsPad)
        {
            switch (code)
            {
                case ABS_X:
                    device.LeftX = Scale(value, device.RangeX);
                    break;
                case ABS_Y:
                    device.LeftY = -Scale(value, device.RangeY); // evdev: down is positive
                    break;
                case ABS_HAT0X:
                    device.HatButtons = (device.HatButtons & ~(PadButtons.DPadLeft | PadButtons.DPadRight))
                        | (value < 0 ? PadButtons.DPadLeft : value > 0 ? PadButtons.DPadRight : PadButtons.None);
                    break;
                case ABS_HAT0Y:
                    device.HatButtons = (device.HatButtons & ~(PadButtons.DPadUp | PadButtons.DPadDown))
                        | (value < 0 ? PadButtons.DPadUp : value > 0 ? PadButtons.DPadDown : PadButtons.None);
                    break;
            }
        }
    }

    private static float Scale(int value, (int Min, int Max) range)
    {
        var mid = (range.Min + range.Max) / 2.0;
        var half = (range.Max - range.Min) / 2.0;

        return half <= 0 ? 0 : (float)Math.Clamp((value - mid) / half, -1, 1);
    }

    private void Remove(Device device)
    {
        foreach (var (path, d) in _devices.ToList())
        {
            if (d == device)
                _devices.Remove(path);
        }

        close(device.Fd);
        _logger.LogDebug("[Overlay] {Name} went away", device.Name);
    }

    public void Dispose()
    {
        foreach (var device in _devices.Values)
            close(device.Fd);

        _devices.Clear();
    }

    /// <summary>Linux <c>_IOC(dir, 'E', nr, size)</c>.</summary>
    private static nuint Ioc(uint direction, int number, int size)
        => (nuint)((direction << 30) | ((uint)size << 16) | ((uint)'E' << 8) | (uint)number);

    private sealed class Device(int fd, string name, bool isPad, bool isKeyboard, int order)
    {
        public int Fd { get; } = fd;
        public string Name { get; } = name;
        public bool IsPad { get; } = isPad;
        public bool IsKeyboard { get; } = isKeyboard;
        public int Order { get; } = order;
        public (int Min, int Max) RangeX { get; set; } = (-32768, 32767);
        public (int Min, int Max) RangeY { get; set; } = (-32768, 32767);
        public PadButtons Buttons { get; set; }
        public PadButtons HatButtons { get; set; }
        public float LeftX { get; set; }
        public float LeftY { get; set; }
    }

    private const int O_RDONLY = 0, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern nint read_fd(int fd, byte[] buffer, nint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, byte[] data);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, int[] data);
}
