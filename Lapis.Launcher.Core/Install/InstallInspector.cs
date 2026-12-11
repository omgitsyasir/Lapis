using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Install;

public enum ExecutablePlatform
{
    Windows,
    Linux,
    Script,
}

/// <param name="RelativePath">From the install folder, <c>/</c>-separated.</param>
/// <param name="Score">Higher is more likely the game itself; only meaningful within one inspection.</param>
public sealed record ExecutableCandidate(string RelativePath, ExecutablePlatform Platform, long Size, int Score);

/// <summary>What a folder of game files turned out to hold.</summary>
/// <param name="Executables">Programs that could play the game, best first.</param>
/// <param name="SteamApiFiles">Relative paths of <c>steam_api*.dll</c> / <c>libsteam_api*.so</c> files.</param>
/// <param name="Protection">DRM and anti-cheat the files themselves give away (names, folders, PE sections).</param>
/// <param name="SteamAppId">From <c>steam_appid.txt</c>, when the folder has one.</param>
public sealed record InstallInspection(
    IReadOnlyList<ExecutableCandidate> Executables,
    IReadOnlyList<string> SteamApiFiles,
    ProtectionInfo Protection,
    string? Engine,
    long? SteamAppId,
    int FileCount,
    long TotalBytes)
{
    public static readonly InstallInspection Empty = new([], [], ProtectionInfo.None, null, null, 0, 0);

    public bool UsesSteamApi => SteamApiFiles.Count > 0;

    public ExecutableCandidate? Primary => Executables.Count > 0 ? Executables[0] : null;
}

/// <summary>
/// Reads a game folder without changing it: which programs could play it, whether it talks to Steam, and which
/// DRM or anti-cheat it carries. This is the pipeline's "inspect" step and the overlay providers' second
/// opinion: a title whose files show Denuvo, EasyAntiCheat or BattlEye is never given an emulator automatically,
/// whatever its store page said.
/// </summary>
public static class InstallInspector
{
    /// <summary>How deep programs are looked for.</summary>
    public const int MaxExecutableDepth = 3;

    private static readonly EnumerationOptions Entries = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
    };

    // Folders Lapis or other tools keep in the install folder: not part of the game
    private static readonly string[] Skipped = [".lapis-vanilla", ".lancommander", ".lapispacker", ".git"];

    // Not the game: installers, uninstallers, redistributables, crash reporters
    private static readonly string[] NotTheGame =
    [
        "unins", "uninstall", "setup", "install", "vc_redist", "vcredist", "dxsetup", "dotnet", "directx", "oalinst",
        "crashhandler", "crashreport", "crashpad", "unitycrashhandler", "ue4prereq", "ueprereq", "redist", "updater", "patcher",
        "easyanticheat_setup", "eac_launcher", "bugreport", "launcherhelper", "webhelper",
    ];

    private static readonly string[] ScriptExtensions = [".sh", ".x86", ".x86_64", ".appimage", ".run", ".bin"];

    /// <summary>Folder or file names (lowercase, no punctuation) that mean a DRM or anti-cheat, by what to call it.</summary>
    private static readonly (string Name, bool IsAntiCheat, string[] Markers)[] Markers =
    [
        ("Denuvo", false, ["denuvo"]),
        ("VMProtect", false, ["vmprotect"]),
        ("EasyAntiCheat", true, ["easyanticheat", "startprotectedgame", "eacsetup"]),
        ("BattlEye", true, ["battleye", "beservice", "beclient"]),
        ("GameGuard", true, ["gameguard", "npggnt", "npgg"]),
        ("XIGNCODE3", true, ["xigncode", "x3xem"]),
        ("Vanguard", true, ["vgkexe", "vgcexe"]),
        ("FACEIT", true, ["faceitac"]),
        ("EQU8", true, ["equ8"]),
    ];

    /// <summary>Reads <paramref name="root"/>; <see cref="InstallInspection.Empty"/> when it isn't a folder.</summary>
    /// <param name="title">The game's title, to prefer a program named like it.</param>
    public static InstallInspection Inspect(string root, string? title = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
            return InstallInspection.Empty;

        var executables = new List<ExecutableCandidate>();
        var steamApi = new List<string>();
        var drm = new SortedSet<string>(StringComparer.Ordinal);
        var antiCheat = new SortedSet<string>(StringComparer.Ordinal);
        string? engine = null;
        long? appId = null;
        var count = 0;
        long total = 0;

        var pending = new Stack<(string Path, string Prefix, int Depth)>();
        pending.Push((root, "", 0));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (path, prefix, depth) = pending.Pop();
            FileSystemInfo[] children;

            try
            {
                children = new DirectoryInfo(path).GetFileSystemInfos("*", Entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var relative = prefix + child.Name;

                if (child is DirectoryInfo directory)
                {
                    if (child.LinkTarget != null || Skipped.Contains(child.Name, StringComparer.OrdinalIgnoreCase))
                        continue;

                    Mark(child.Name, drm, antiCheat);
                    engine ??= EngineOfFolder(child.Name);
                    pending.Push((directory.FullName, relative + "/", depth + 1));
                    continue;
                }

                var file = (FileInfo)child;
                long size;

                try
                {
                    size = file.Length;
                }
                catch (IOException)
                {
                    continue;
                }

                count++;
                total += size;
                Mark(child.Name, drm, antiCheat);
                engine ??= EngineOfFile(child.Name);

                if (IsSteamApi(child.Name))
                {
                    steamApi.Add(relative);
                    continue;
                }

                if (child.Name.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase) && depth <= 1 && appId == null)
                    appId = ReadAppId(file.FullName);

                if (depth <= MaxExecutableDepth && ExecutableOf(file, relative, depth, title) is { } candidate)
                    executables.Add(candidate);
            }
        }

        var ordered = executables.OrderByDescending(e => e.Score).ThenBy(e => e.RelativePath, StringComparer.Ordinal).ToList();

        // Packers and DRM wrappers leave their section names in the programs themselves
        foreach (var program in ordered.Where(e => e.Platform == ExecutablePlatform.Windows).Take(6))
        {
            foreach (var section in PeSectionNames(Path.Combine(root, program.RelativePath.Replace('/', Path.DirectorySeparatorChar))))
            {
                if (section == ".bind")
                    drm.Add("SteamStub");
                else if (section.StartsWith(".vmp", StringComparison.Ordinal))
                    drm.Add("VMProtect");
                else if (section is ".themida" or ".winlice")
                    drm.Add("Themida");
            }
        }

        var protection = new ProtectionInfo(drm.ToList(), antiCheat.ToList());

        return new InstallInspection(
            ordered,
            steamApi.OrderBy(p => p, StringComparer.Ordinal).ToList(),
            protection,
            engine,
            appId,
            count,
            total);
    }

    /// <summary>What <paramref name="found" /> adds to what a store said about the game's protection.</summary>
    public static ProtectionInfo Merge(ProtectionInfo known, ProtectionInfo found)
    {
        if (!found.IsKnown)
            return known;

        return known with
        {
            Drm = known.Drm.Union(found.Drm, StringComparer.OrdinalIgnoreCase).ToList(),
            AntiCheat = known.AntiCheat.Union(found.AntiCheat, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    public static bool IsSteamApi(string fileName)
        => (fileName.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
           || (fileName.StartsWith("libsteam_api", StringComparison.OrdinalIgnoreCase) && fileName.Contains(".so", StringComparison.OrdinalIgnoreCase));

    private static void Mark(string name, SortedSet<string> drm, SortedSet<string> antiCheat)
    {
        var normalized = Normalize(name);

        foreach (var (label, isAntiCheat, markers) in Markers)
        {
            if (markers.Any(normalized.Contains))
                (isAntiCheat ? antiCheat : drm).Add(label);
        }
    }

    private static string Normalize(string name) => new(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string? EngineOfFolder(string name)
        => name.Equals("Engine", StringComparison.OrdinalIgnoreCase) ? "Unreal Engine" : null;

    private static string? EngineOfFile(string name)
    {
        if (name.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase) || name.Equals("UnityPlayer.so", StringComparison.OrdinalIgnoreCase))
            return "Unity";

        if (name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase))
            return "Godot";

        if (name.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase))
            return "Unreal Engine";

        return null;
    }

    private static long? ReadAppId(string path)
    {
        try
        {
            var text = File.ReadAllText(path).Trim();

            return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ExecutableCandidate? ExecutableOf(FileInfo file, string relative, int depth, string? title)
    {
        var name = file.Name;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var stem = Normalize(Path.GetFileNameWithoutExtension(name));

        if (NotTheGame.Any(stem.Contains))
            return null;

        ExecutablePlatform platform;

        if (extension == ".exe")
        {
            platform = ExecutablePlatform.Windows;
        }
        else if (extension == ".sh" || ScriptExtensions.Contains(extension))
        {
            platform = extension == ".sh" ? ExecutablePlatform.Script : ExecutablePlatform.Linux;

            // Only a program has the ELF magic or a shebang; plain data with these extensions doesn't
            if (!LooksExecutable(file.FullName))
                return null;
        }
        else if (extension.Length == 0 && file.Length > 4096 && LooksExecutable(file.FullName))
        {
            platform = ExecutablePlatform.Linux;
        }
        else
        {
            return null;
        }

        var score = 100 - depth * 15;

        if (title != null && Normalize(title) is { Length: > 0 } wanted)
        {
            if (stem == wanted)
                score += 60;
            else if (stem.Contains(wanted) || wanted.Contains(stem))
                score += 30;
        }

        // Bigger programs are more likely the game than a launcher stub
        score += (int)Math.Min(25, Math.Log2(Math.Max(1, file.Length / 1024.0)));

        if (stem.EndsWith("shipping", StringComparison.Ordinal))
            score -= 5; // Unreal's root stub starts it; either works

        if (stem.Contains("launcher", StringComparison.Ordinal))
            score -= 10;

        return new ExecutableCandidate(relative, platform, file.Length, score);
    }

    /// <summary>The section names of a PE file (read from its first 4 KB); empty for anything else.</summary>
    internal static IReadOnlyList<string> PeSectionNames(string path)
    {
        try
        {
            var head = new byte[4096];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = stream.Read(head, 0, head.Length);

            if (read < 0x40 || head[0] != 'M' || head[1] != 'Z')
                return [];

            var pe = BitConverter.ToInt32(head, 0x3C);

            if (pe <= 0 || pe + 24 > read || head[pe] != 'P' || head[pe + 1] != 'E')
                return [];

            var sections = BitConverter.ToUInt16(head, pe + 6);
            var optional = BitConverter.ToUInt16(head, pe + 20);
            var table = pe + 24 + optional;
            var names = new List<string>();

            for (var i = 0; i < sections && table + (i + 1) * 40 <= read; i++)
            {
                var name = head.AsSpan(table + i * 40, 8);
                var end = name.IndexOf((byte)0);

                names.Add(System.Text.Encoding.ASCII.GetString(end < 0 ? name : name[..end]).ToLowerInvariant());
            }

            return names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The ELF magic or a <c>#!</c> shebang at the start of the file.</summary>
    public static bool LooksExecutable(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[4];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = stream.Read(head);

            return read >= 4 && head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F'
                   || read >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
