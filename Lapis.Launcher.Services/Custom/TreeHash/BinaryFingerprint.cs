using System.Buffers.Binary;
using System.Text;

namespace Lapis.Launcher.Services.Custom.TreeHash;

/// <summary>
/// What a game's executables and Steam API libraries are, recorded in <c>lapis_tree.json</c> beside their hashes
/// and never part of the root hash, so these heuristics can change without changing any tree's hash.
/// </summary>
/// <param name="Format"><c>pe</c>, <c>elf</c> or <c>unknown</c>.</param>
/// <param name="Machine"><c>x86</c>, <c>x64</c>, <c>arm64</c>, <c>arm</c>, or the machine number in hex.</param>
/// <param name="Subsystem">PE only: <c>gui</c>, <c>console</c>, or the number.</param>
/// <param name="Timestamp">PE only: the COFF header's TimeDateStamp.</param>
/// <param name="SteamStub">PE only: has a <c>.bind</c> section (SteamStub DRM).</param>
/// <param name="SteamApi">Named like the Steam API library (<c>steam_api*.dll</c>, <c>libsteam_api*.so</c>).</param>
public sealed record BinaryFingerprint(string Format, string? Machine, string? Subsystem, uint? Timestamp, bool SteamStub, bool SteamApi)
{
    /// <summary>How much of the start of a file <see cref="Read(string, ReadOnlySpan{byte})"/> looks at.</summary>
    public const int HeaderBytes = 64 * 1024;

    /// <summary>Whether <paramref name="fileName"/> is fingerprinted: <c>*.exe</c> and the Steam API libraries.</summary>
    public static bool Applies(string fileName)
        => fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || IsSteamApi(fileName);

    public static bool IsSteamApi(string fileName)
        => (fileName.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
           || (fileName.StartsWith("libsteam_api", StringComparison.OrdinalIgnoreCase) && fileName.Contains(".so", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the fingerprint of a file named <paramref name="fileName"/> from its first bytes.</summary>
    public static BinaryFingerprint Read(string fileName, ReadOnlySpan<byte> header)
    {
        var steamApi = IsSteamApi(fileName);

        if (header.Length >= 0x40 && header[0] == 'M' && header[1] == 'Z')
        {
            var pe = BinaryPrimitives.ReadInt32LittleEndian(header[0x3C..]);

            if (pe > 0 && pe + 24 <= header.Length && header.Slice(pe, 4).SequenceEqual("PE\0\0"u8))
            {
                var coff = header[(pe + 4)..];
                var machine = BinaryPrimitives.ReadUInt16LittleEndian(coff);
                var sections = BinaryPrimitives.ReadUInt16LittleEndian(coff[2..]);
                var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(coff[4..]);
                var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[16..]);
                var optional = pe + 24;
                string? subsystem = null;

                // Subsystem is at offset 68 of both the PE32 and PE32+ optional headers
                if (optionalSize >= 70 && optional + 70 <= header.Length)
                {
                    var value = BinaryPrimitives.ReadUInt16LittleEndian(header[(optional + 68)..]);
                    subsystem = value switch { 2 => "gui", 3 => "console", _ => value.ToString() };
                }

                var steamStub = false;
                var table = optional + optionalSize;

                for (var i = 0; i < sections && table + (i + 1) * 40 <= header.Length; i++)
                {
                    var name = header.Slice(table + i * 40, 8);
                    var end = name.IndexOf((byte)0);

                    if (Encoding.ASCII.GetString(end < 0 ? name : name[..end]) == ".bind")
                        steamStub = true;
                }

                var machineName = machine switch
                {
                    0x014C => "x86",
                    0x8664 => "x64",
                    0xAA64 => "arm64",
                    0x01C4 => "arm",
                    _ => $"0x{machine:x4}",
                };

                return new BinaryFingerprint("pe", machineName, subsystem, timestamp, steamStub, steamApi);
            }
        }

        if (header.Length >= 20 && header[0] == 0x7F && header[1] == 'E' && header[2] == 'L' && header[3] == 'F')
        {
            var littleEndian = header[5] == 1;
            var machine = littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) : BinaryPrimitives.ReadUInt16BigEndian(header[18..]);
            var machineName = machine switch
            {
                3 => "x86",
                62 => "x64",
                183 => "arm64",
                40 => "arm",
                _ => $"0x{machine:x4}",
            };

            return new BinaryFingerprint("elf", machineName, null, null, false, steamApi);
        }

        return new BinaryFingerprint("unknown", null, null, null, false, steamApi);
    }
}
