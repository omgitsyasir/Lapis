namespace Lapis.Launcher.Core.Install;

/// <summary>Reads and sets a file's Unix mode; swapped for a fake where the tests aren't on Unix.</summary>
public interface IFileModes
{
    bool IsSupported { get; }

    UnixFileMode Get(string path);

    void Set(string path, UnixFileMode mode);
}

public sealed class UnixFileModes : IFileModes
{
    public static readonly UnixFileModes Instance = new();

    public bool IsSupported => !OperatingSystem.IsWindows();

    public UnixFileMode Get(string path) => File.GetUnixFileMode(path);

    public void Set(string path, UnixFileMode mode) => File.SetUnixFileMode(path, mode);
}

/// <summary>
/// <c>lapis-tree-v1</c> ignores file modes, so a build that came through a Windows peer, a zip or an NTFS drive
/// arrives on Linux and SteamOS with no execute bits: Lapis puts them back on the programs. Only programs get
/// them: a file whose first bytes are the ELF magic or a <c>#!</c> shebang (plus the candidates the inspector
/// chose), never data files, so the folder isn't made executable wholesale.
/// </summary>
public static class PosixExecutableBits
{
    private const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    // Programs with these names are checked; a plain data file isn't read at all
    private static readonly string[] ProgramExtensions = [".sh", ".x86", ".x86_64", ".appimage", ".run", ".bin", ".py", ".pl"];

    // Shared libraries are mapped, not executed, and Windows files are left alone
    private static readonly string[] NeverExecutable = [".so", ".dll", ".exe", ".dylib", ".txt", ".json", ".xml", ".png", ".jpg", ".ini", ".cfg", ".pak", ".pck", ".dat", ".bank", ".wav", ".ogg", ".mp3", ".mp4", ".webm", ".ttf", ".otf", ".md"];

    /// <summary>
    /// Gives the programs under <paramref name="root"/> (and <paramref name="alsoThese"/>, relative paths) their
    /// execute bits. Returns the relative paths changed; empty off Unix. Never throws for one file.
    /// </summary>
    public static IReadOnlyList<string> Restore(string root, IEnumerable<string>? alsoThese = null, IFileModes? modes = null, CancellationToken cancellationToken = default)
    {
        modes ??= UnixFileModes.Instance;

        if (!modes.IsSupported || !Directory.Exists(root))
            return [];

        var changed = new List<string>();
        var forced = new HashSet<string>(alsoThese ?? [], StringComparer.Ordinal);

        foreach (var forcedPath in forced)
        {
            var full = Path.Combine(root, forcedPath.Replace('/', Path.DirectorySeparatorChar));

            if (File.Exists(full) && Grant(full, modes))
                changed.Add(forcedPath);
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };

        foreach (var file in Directory.EnumerateFiles(root, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');

            if (relative.StartsWith(".lapis-vanilla/", StringComparison.Ordinal) || forced.Contains(relative) || !Qualifies(file))
                continue;

            if (Grant(file, modes))
                changed.Add(relative);
        }

        changed.Sort(StringComparer.Ordinal);
        return changed;
    }

    /// <summary>Gives <paramref name="path"/> its execute bit if it lacks one (a launch's own program). True when it changed it.</summary>
    public static bool Ensure(string path, IFileModes? modes = null)
    {
        modes ??= UnixFileModes.Instance;
        return modes.IsSupported && File.Exists(path) && Grant(path, modes);
    }

    /// <summary>Whether <paramref name="path"/> is a program that has no execute bit.</summary>
    public static bool NeedsBits(string path, IFileModes? modes = null)
    {
        modes ??= UnixFileModes.Instance;

        try
        {
            return modes.IsSupported && File.Exists(path) && (modes.Get(path) & Execute) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Qualifies(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();

        if (NeverExecutable.Contains(extension) || extension.StartsWith(".so", StringComparison.Ordinal))
            return false;

        if (extension.Length != 0 && !ProgramExtensions.Contains(extension))
            return false;

        return InstallInspector.LooksExecutable(file);
    }

    private static bool Grant(string path, IFileModes modes)
    {
        try
        {
            var mode = modes.Get(path);

            if ((mode & UnixFileMode.UserExecute) != 0)
                return false;

            // Execute wherever the file can already be read
            var add = UnixFileMode.UserExecute;

            if ((mode & UnixFileMode.GroupRead) != 0)
                add |= UnixFileMode.GroupExecute;

            if ((mode & UnixFileMode.OtherRead) != 0)
                add |= UnixFileMode.OtherExecute;

            modes.Set(path, mode | add);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
