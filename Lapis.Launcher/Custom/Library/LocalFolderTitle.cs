using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// A readable title for a game folder with no manifest. Its name, unless that's a GUID (installs named after a
/// game id), then: the only named sub-folder that holds programs (when the folder has none of its own), the main
/// program's product name, its file name tidied (Unreal's <c>-Win64-Shipping</c> and the like taken off), and
/// last the folder name after all.
/// </summary>
public static partial class LocalFolderTitle
{
    /// <summary>Product names that name an engine or a stub, not a game.</summary>
    private static readonly HashSet<string> GenericProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        "UnrealGame", "Unreal Engine", "Unreal", "UE4Game", "UE5Game", "BootstrapPackagedGame", "Unity", "Unity Player",
        "UnityPlayer", "Godot Engine", "Bootstrap", "Launcher", "Game", "Application",
    };

    /// <summary>Sub-folders that hold an install's extras, not the game: never its title or its main program.</summary>
    private static readonly HashSet<string> SupportFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Redist", "_Redist", "Redists", "_CommonRedist", "CommonRedist", "Redistributables", "Prerequisites", "DirectX",
        "Uninstall", "Uninstaller", "Installer", "Support", "Engine", "Runtime", "Tools", "Artbook", "Soundtrack", "OST",
        "Extras", "Bonus", "Goodies", "Manual", "Docs", "__Installer", "_Installer",
    };

    /// <summary>Sub-folder names that say where the game is, not what it is: the program inside names it.</summary>
    private static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Retail", "Game", "Bin", "Binaries", "Win64", "Win32", "x64", "x86", "App", "Release", "Shipping", "Data",
        "Content", "Client", "Build", "Windows", "WindowsNoEditor",
    };

    public static string For(string folder, string name)
    {
        if (!IsIdLike(name))
            return name;

        try
        {
            var pool = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly).Where(LocalFolderScanner.IsExecutable).ToList();

            if (pool.Count == 0)
            {
                var withPrograms = Directory.EnumerateDirectories(folder)
                    .Where(d => Path.GetFileName(d) is var n && !n.StartsWith('.') && !SupportFolders.Contains(n))
                    .Select(d => (Folder: d, Programs: LocalFolderScanner.FindExecutables(d, 2)))
                    .Where(d => d.Programs.Count > 0)
                    .ToList();

                if (withPrograms.Count == 1 && Path.GetFileName(withPrograms[0].Folder) is var only && !IsIdLike(only) && !GenericFolders.Contains(only))
                    return only;

                pool = withPrograms.SelectMany(d => d.Programs).ToList();
            }

            var main = pool.OrderByDescending(SizeOf).FirstOrDefault();

            if (main != null)
            {
                if (ProductName(main) is { } product)
                    return product;

                if (Tidy(Path.GetFileNameWithoutExtension(main)) is { Length: > 0 } tidied)
                    return tidied;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return name;
    }

    /// <summary>A product name without trademark signs (and the U+FFFD they become when misdecoded).</summary>
    public static string CleanProduct(string product)
        => Spaces().Replace(new string(product.Where(c => c is not ('\u00AE' or '\u2122' or '\u00A9' or '\uFFFD')).ToArray()), " ").Replace(" :", ":").Trim();

    /// <summary>Whether a folder name is an id, not a title: a GUID, or a long run of hex digits.</summary>
    public static bool IsIdLike(string name)
        => Guid.TryParse(name, out _) || HexRun().IsMatch(name);

    /// <summary>A program's file name without build suffixes, with spaces between words.</summary>
    public static string Tidy(string fileName)
    {
        var text = BuildSuffix().Replace(fileName, "");
        text = text.Replace('_', ' ').Replace('-', ' ').Trim();
        text = CamelBoundary().Replace(text, " ");
        return Spaces().Replace(text, " ").Trim();
    }

    private static string? ProductName(string file)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(file);
            var product = info.ProductName is { } raw ? CleanProduct(raw) : null;

            return string.IsNullOrWhiteSpace(product) || GenericProducts.Contains(product) || IsIdLike(product) ? null : product;
        }
        catch
        {
            return null;
        }
    }

    private static long SizeOf(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch
        {
            return 0;
        }
    }

    [GeneratedRegex("^[0-9a-fA-F]{16,}$")]
    private static partial Regex HexRun();

    [GeneratedRegex(@"([-_.]?(Win64|Win32|WinGDK|Linux|Mac)?[-_.]?(Shipping|Development|Test)$)|([-_.](x64|x86|64|32|dx11|dx12|vulkan)$)", RegexOptions.IgnoreCase)]
    private static partial Regex BuildSuffix();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[0-9])(?=[A-Z][a-z])")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
