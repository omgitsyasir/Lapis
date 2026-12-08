using System;
using System.Collections.Generic;

namespace LANCommander.Launcher.Custom.Overlay.Input;

/// <summary>
/// Reads controllers and the keyboard globally, whichever window has focus, for the overlay. Polled from one
/// background thread; implementations need not be thread-safe.
/// </summary>
public interface IOverlayInputBackend : IDisposable
{
    /// <summary>What it reads with, for logs: <c>XInput 1.4 (Guide)</c>, <c>evdev</c>, ...</summary>
    string Description { get; }

    /// <summary>The connected controllers, as they are now.</summary>
    IReadOnlyList<PadState> PollPads();

    /// <summary>Whether <paramref name="hotkey"/> is held now, exactly (see <see cref="OverlayHotkey.Matches"/>).</summary>
    bool IsHotkeyDown(OverlayHotkey hotkey);

    /// <summary>Creates the backend for this platform.</summary>
    static IOverlayInputBackend Create(Microsoft.Extensions.Logging.ILogger logger)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return new XInputBackend(logger);

            if (OperatingSystem.IsLinux())
                return new EvdevBackend(logger);
        }
        catch (Exception ex)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "[Overlay] Controller input isn't available; the overlay opens from the keyboard only");
        }

        return new NullInputBackend();
    }
}

/// <summary>Nothing to read: the platform has no backend.</summary>
public sealed class NullInputBackend : IOverlayInputBackend
{
    public string Description => "none";

    public IReadOnlyList<PadState> PollPads() => Array.Empty<PadState>();

    public bool IsHotkeyDown(OverlayHotkey hotkey) => false;

    public void Dispose()
    {
    }
}
