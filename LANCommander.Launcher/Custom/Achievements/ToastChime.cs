using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LANCommander.SDK;

namespace LANCommander.Launcher.Custom.Achievements;

/// <summary>
/// The soft two-note chime an unlock toast plays: synthesised once (a 16-bit mono WAV, no asset to ship), played
/// asynchronously with <c>PlaySound</c> on Windows and <c>paplay</c>/<c>aplay</c> on Linux. Never throws.
/// </summary>
public static class ToastChime
{
    private const int SampleRate = 22050;

    private static readonly Lazy<byte[]> Wav = new(Synthesize);
    private static GCHandle _pinned;
    private static string? _file;

    public static void Play()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // SND_ASYNC reads the buffer while playing: keep it pinned for the life of the process
                if (!_pinned.IsAllocated)
                    _pinned = GCHandle.Alloc(Wav.Value, GCHandleType.Pinned);

                PlaySound(_pinned.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
            else if (OperatingSystem.IsLinux())
            {
                if (_file == null || !File.Exists(_file))
                {
                    var path = AppPaths.GetConfigPath("Cache", "Lapis", "chime.wav");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, Wav.Value);
                    _file = path;
                }

                if (!TryStart("paplay", _file))
                    TryStart("aplay", $"-q {_file}");
            }
        }
        catch
        {
            // A chime is a nicety
        }
    }

    /// <summary>The chime as WAV bytes: E6 then B6, soft attack, exponential decay, low volume.</summary>
    public static byte[] Synthesize()
    {
        var notes = new (double Frequency, double Start, double Length)[] { (1318.5, 0.0, 0.32), (1975.5, 0.09, 0.42) };
        var total = (int)(SampleRate * 0.55);
        var samples = new double[total];

        foreach (var (frequency, start, length) in notes)
        {
            var from = (int)(start * SampleRate);
            var count = Math.Min((int)(length * SampleRate), total - from);

            for (var i = 0; i < count; i++)
            {
                var t = (double)i / SampleRate;
                var attack = Math.Min(1, t / 0.008);
                var envelope = attack * Math.Exp(-t * 9);
                samples[from + i] += 0.16 * envelope * (Math.Sin(2 * Math.PI * frequency * t) + 0.25 * Math.Sin(4 * Math.PI * frequency * t));
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataBytes = total * 2;

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);

        foreach (var sample in samples)
            writer.Write((short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue));

        writer.Flush();
        return stream.ToArray();
    }

    private static bool TryStart(string file, string arguments)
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

            return process != null;
        }
        catch
        {
            return false;
        }
    }

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
