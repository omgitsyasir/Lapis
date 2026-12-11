using System.Runtime.InteropServices;
using Lapis.Launcher.Core.Overlays;

namespace Lapis.Launcher.Drivers.P2P;

/// <summary>
/// The folder a peer pulls a game from. Normally the install folder itself; when an overlay is on it, a
/// <i>base view</i> built beside it: every file except the overlay's added ones and <c>.lapis-vanilla/</c>, with
/// the replaced files' originals put back (from <c>.lapis-vanilla/files/</c>). The base's tree hash never counts
/// the overlay, so the view hashes the same as the folder's base and a peer with a different overlay shares one
/// swarm with it. Files are hard-linked where the file system allows, else copied.
/// </summary>
public static class BaseViewBuilder
{
    /// <summary>Whether anything on the folder is an overlay.</summary>
    public static bool HasOverlay(string installDirectory) => OverlayLayerWriter.ReadAll(installDirectory).Count > 0;

    /// <returns>The folder to share: <paramref name="installDirectory"/> when it has no overlay, else the view under <paramref name="viewFolder"/>.</returns>
    public static string Prepare(string installDirectory, string viewFolder)
    {
        var overlays = OverlayLayerWriter.ReadAll(installDirectory);

        if (overlays.Count == 0)
            return installDirectory;

        var added = overlays.SelectMany(o => o.Files).Where(f => !f.Replaced).Select(f => Normalize(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var replaced = overlays.SelectMany(o => o.Files).Where(f => f.Replaced).Select(f => Normalize(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(viewFolder))
            Directory.Delete(viewFolder, recursive: true);

        Directory.CreateDirectory(viewFolder);
        var vanilla = Path.Combine(installDirectory, OverlayLayerWriter.VanillaFolder);

        foreach (var file in Directory.EnumerateFiles(installDirectory, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            var relative = Normalize(Path.GetRelativePath(installDirectory, file));

            if (relative.StartsWith(OverlayLayerWriter.VanillaFolder + "/", StringComparison.OrdinalIgnoreCase) || added.Contains(relative))
                continue;

            var source = replaced.Contains(relative) ? Path.Combine(vanilla, "files", relative.Replace('/', Path.DirectorySeparatorChar)) : file;

            if (!File.Exists(source))
                throw new IOException($"The original of {relative} is missing from {OverlayLayerWriter.VanillaFolder}/files.");

            var target = Path.Combine(viewFolder, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            LinkOrCopy(source, target);
        }

        return viewFolder;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static void LinkOrCopy(string source, string target)
    {
        try
        {
            if (TryHardLink(source, target))
                return;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException)
        {
            // Copied below
        }

        File.Copy(source, target, overwrite: true);
    }

    private static bool TryHardLink(string source, string target)
    {
        if (OperatingSystem.IsWindows())
            return Native.CreateHardLinkW(target, source, IntPtr.Zero);

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            return Native.link(source, target) == 0;

        return false;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

        [DllImport("libc", SetLastError = true)]
        public static extern int link(string oldPath, string newPath);
    }
}
