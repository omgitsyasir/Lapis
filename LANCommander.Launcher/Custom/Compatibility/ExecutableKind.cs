using System;
using System.IO;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>What a game's start file is, as far as choosing native or a compatibility runner goes.</summary>
public enum ExecutableKind
{
    /// <summary>Not found, or nothing recognisable: left as it is.</summary>
    Unknown,

    /// <summary>A Linux ELF binary.</summary>
    Elf,

    /// <summary>A shell script (<c>#!</c>, or <c>.sh</c>).</summary>
    Script,

    /// <summary>A Windows program (<c>MZ</c> header, or <c>.exe</c>, <c>.bat</c>, <c>.cmd</c>, <c>.com</c>, <c>.msi</c>, <c>.lnk</c>).</summary>
    Windows,
}

public static class ExecutableKindDetector
{
    /// <summary>
    /// Reads the file's first bytes (ELF magic, <c>MZ</c>, <c>#!</c>) and falls back to its extension when it
    /// can't be read. Magic wins over the extension: a Linux build named <c>game.exe</c> still runs natively.
    /// </summary>
    public static ExecutableKind Detect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return ExecutableKind.Unknown;

        try
        {
            if (File.Exists(path))
            {
                Span<byte> header = stackalloc byte[4];
                int read;

                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

                if (FromHeader(header[..read]) is { } kind)
                    return kind;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return FromExtension(path);
    }

    public static ExecutableKind? FromHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
            return ExecutableKind.Elf;

        if (header.Length >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
            return ExecutableKind.Windows;

        if (header.Length >= 2 && header[0] == (byte)'#' && header[1] == (byte)'!')
            return ExecutableKind.Script;

        return null;
    }

    public static ExecutableKind FromExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".exe" or ".bat" or ".cmd" or ".com" or ".msi" or ".lnk" => ExecutableKind.Windows,
        ".sh" => ExecutableKind.Script,
        ".x86_64" or ".x86" or ".elf" or ".appimage" => ExecutableKind.Elf,
        _ => ExecutableKind.Unknown,
    };
}
