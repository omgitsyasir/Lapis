using System;
using System.Collections.Generic;
using System.Linq;

namespace LANCommander.Launcher.Custom.Overlay;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
    Meta = 8,
}

/// <summary>
/// A global keyboard shortcut such as <c>Shift+Tab</c> or <c>Ctrl+Alt+O</c>: modifiers plus one key. The key
/// is kept by name and mapped to each platform's codes (<see cref="WindowsVirtualKey"/>, <see cref="LinuxKeyCode"/>).
/// </summary>
public sealed record OverlayHotkey(HotkeyModifiers Modifiers, string Key)
{
    public static readonly OverlayHotkey Default = new(HotkeyModifiers.Shift, "Tab");

    /// <summary>Key names, each with its Windows virtual-key code and Linux evdev code.</summary>
    private static readonly Dictionary<string, (int Vk, int Evdev)> Keys = BuildKeys();

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["`"] = "Backquote", ["Grave"] = "Backquote", ["Tilde"] = "Backquote", ["Esc"] = "Escape",
        ["Ins"] = "Insert", ["Del"] = "Delete", ["PgUp"] = "PageUp", ["PgDn"] = "PageDown", ["Return"] = "Enter",
    };

    public override string ToString()
    {
        var parts = new List<string>();

        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Meta)) parts.Add("Win");

        parts.Add(Key);
        return string.Join("+", parts);
    }

    /// <summary>
    /// The shortcut is down: its key is, and exactly its modifiers are (so <c>Ctrl+Shift+Tab</c> isn't <c>Shift+Tab</c>).
    /// </summary>
    public bool Matches(HotkeyModifiers modifiersDown, bool keyDown) => keyDown && modifiersDown == Modifiers;

    /// <summary>The Windows virtual-key code of <see cref="Key"/>.</summary>
    public int WindowsVirtualKey => Keys[Key].Vk;

    /// <summary>The Linux evdev <c>KEY_*</c> code of <see cref="Key"/>.</summary>
    public int LinuxKeyCode => Keys[Key].Evdev;

    /// <summary>
    /// Reads <c>Mod+Mod+Key</c>, ignoring case and spaces: modifiers <c>Ctrl</c>/<c>Control</c>, <c>Shift</c>,
    /// <c>Alt</c>, <c>Win</c>/<c>Meta</c>/<c>Super</c>; keys A-Z, 0-9, F1-F12, Tab, Backquote, Escape, Space,
    /// Enter, Insert, Delete, Home, End, PageUp, PageDown. Exactly one key; a bare letter or digit needs a modifier,
    /// so typing in a game never opens the overlay.
    /// </summary>
    public static bool TryParse(string? text, out OverlayHotkey hotkey)
    {
        hotkey = Default;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var modifiers = HotkeyModifiers.None;
        string? key = null;

        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0)
                return false;

            var modifier = raw.ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifiers.Ctrl,
                "shift" => HotkeyModifiers.Shift,
                "alt" => HotkeyModifiers.Alt,
                "win" or "meta" or "super" or "cmd" => HotkeyModifiers.Meta,
                _ => HotkeyModifiers.None,
            };

            if (modifier != HotkeyModifiers.None)
            {
                modifiers |= modifier;
                continue;
            }

            if (key != null)
                return false;

            var name = Aliases.TryGetValue(raw, out var alias) ? alias : raw;
            key = Keys.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

            if (key == null)
                return false;
        }

        if (key == null)
            return false;

        if (modifiers == HotkeyModifiers.None && key.Length == 1)
            return false;

        hotkey = new OverlayHotkey(modifiers, key);
        return true;
    }

    private static Dictionary<string, (int, int)> BuildKeys()
    {
        var keys = new Dictionary<string, (int, int)>(StringComparer.Ordinal)
        {
            ["Tab"] = (0x09, 15),
            ["Backquote"] = (0xC0, 41),
            ["Escape"] = (0x1B, 1),
            ["Space"] = (0x20, 57),
            ["Enter"] = (0x0D, 28),
            ["Insert"] = (0x2D, 110),
            ["Delete"] = (0x2E, 111),
            ["Home"] = (0x24, 102),
            ["End"] = (0x23, 107),
            ["PageUp"] = (0x21, 104),
            ["PageDown"] = (0x22, 109),
        };

        // evdev numbers letters by keyboard row
        const string qwerty = "QWERTYUIOP";
        const string asdf = "ASDFGHJKL";
        const string zxcv = "ZXCVBNM";

        for (var i = 0; i < qwerty.Length; i++) keys[qwerty[i].ToString()] = (qwerty[i], 16 + i);
        for (var i = 0; i < asdf.Length; i++) keys[asdf[i].ToString()] = (asdf[i], 30 + i);
        for (var i = 0; i < zxcv.Length; i++) keys[zxcv[i].ToString()] = (zxcv[i], 44 + i);

        // KEY_1 = 2 ... KEY_9 = 10, KEY_0 = 11
        for (var d = 1; d <= 9; d++) keys[d.ToString()] = ('0' + d, 1 + d);
        keys["0"] = ('0', 11);

        // KEY_F1 = 59 ... KEY_F10 = 68, KEY_F11 = 87, KEY_F12 = 88
        for (var f = 1; f <= 12; f++)
            keys["F" + f] = (0x70 + f - 1, f <= 10 ? 58 + f : 76 + f);

        return keys;
    }
}
