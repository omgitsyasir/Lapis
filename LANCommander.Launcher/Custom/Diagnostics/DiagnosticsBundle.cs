using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Custom.Contracts;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.SDK;

namespace LANCommander.Launcher.Custom.Diagnostics;

/// <summary>
/// Builds the zip Settings → Integrations exports for bug reports: recent logs, the cached Bridge Profile
/// and local override, the server capability handshake, and the launcher settings with secrets removed.
/// Every text file in it goes through <see cref="DiagnosticsRedactor"/>.
/// </summary>
public sealed class DiagnosticsBundle(LapisCapabilityService capabilities, BridgeProfileStore profiles)
{
    /// <summary>How many of the newest log files go in.</summary>
    public const int MaxLogFiles = 5;

    /// <summary>The tail of each log kept, in bytes.</summary>
    public const int MaxLogBytes = 2 * 1024 * 1024;

    /// <summary>The bundle's suggested file name, e.g. <c>lapis-diagnostics-20261207-153000.zip</c>.</summary>
    public static string SuggestedFileName(DateTime now) => $"lapis-diagnostics-{now:yyyyMMdd-HHmmss}.zip";

    /// <summary>Where a bundle goes when there's no window to ask in: <c>Diagnostics/</c> in the data folder.</summary>
    public static string DefaultDirectory => Path.Combine(AppPaths.GetConfigDirectory(), "Diagnostics");

    /// <summary>Writes the bundle to <paramref name="destination"/>.</summary>
    public async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        var configDirectory = AppPaths.GetConfigDirectory();

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);

        await AddTextAsync(zip, "README.txt", Readme());
        await AddTextAsync(zip, "about.json", Serialize(About(configDirectory)));
        await AddTextAsync(zip, "capabilities.json", Serialize(new
        {
            kind = capabilities.Kind.ToString(),
            server = capabilities.ServerKey,
            capabilities = capabilities.Capabilities,
        }));

        var cached = profiles.GetCachedDefault();

        await AddTextAsync(zip, "bridge-profile/default.json", cached == null ? "null" : Serialize(cached));
        await AddTextAsync(zip, "bridge-profile/override.json", Serialize(profiles.GetOverride()));

        var settingsPath = Path.Combine(configDirectory, LANCommander.SDK.Models.Settings.SETTINGS_FILE_NAME);

        await AddTextAsync(zip, "settings.redacted.yml", File.Exists(settingsPath)
            ? DiagnosticsRedactor.RedactYaml(await ReadSharedAsync(settingsPath, int.MaxValue, cancellationToken))
            : "# No settings file");

        foreach (var log in RecentLogs(configDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            await AddTextAsync(zip, $"logs/{log.Name}", DiagnosticsRedactor.RedactText(await ReadSharedAsync(log.FullName, MaxLogBytes, cancellationToken)));
        }
    }

    /// <summary>Writes the bundle to a new file under <paramref name="directory"/> and returns its path.</summary>
    public async Task<string> WriteToDirectoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, SuggestedFileName(DateTime.Now));

        await using (var file = File.Create(path))
            await WriteAsync(file, cancellationToken);

        return path;
    }

    /// <summary>The newest log files, from the launcher's <c>Logs</c> folder.</summary>
    internal static IEnumerable<FileInfo> RecentLogs(string configDirectory)
    {
        var directory = new DirectoryInfo(Path.Combine(configDirectory, "Logs"));

        if (!directory.Exists)
            return [];

        return directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly)
            .Where(f => f.Extension is ".log" or ".txt" or ".json")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(MaxLogFiles);
    }

    private static object About(string configDirectory) => new
    {
        lapis = LapisVersionInfo.Display,
        lapisVersion = LapisVersionInfo.Version,
        lancommanderVersion = LapisVersionInfo.LANCommanderVersion,
        exported = DateTimeOffset.Now,
        os = RuntimeInformation.OSDescription,
        architecture = RuntimeInformation.OSArchitecture.ToString(),
        runtime = RuntimeInformation.FrameworkDescription,
        dataFolder = DiagnosticsRedactor.RedactText(configDirectory),
    };

    private static string Readme() => $"""
        {LapisVersionInfo.Display} diagnostics bundle

        about.json              launcher version, OS and runtime
        capabilities.json       what the connected server said it supports (GET /api/Custom/Capabilities)
        bridge-profile/         the cached default Bridge Profile and this computer's local override
        settings.redacted.yml   launcher settings; tokens, passwords, keys and connection strings removed
        logs/                   the newest {MaxLogFiles} log files (last {MaxLogBytes / 1024 / 1024} MB of each)

        Secrets and your user folder's path are replaced with <redacted> and ~ in every file.
        Look it over before you share it.
        """;

    private static string Serialize(object? value) => DiagnosticsRedactor.RedactText(JsonSerializer.Serialize(value, Pretty));

    private static readonly JsonSerializerOptions Pretty = new(LapisApiClient.Json) { WriteIndented = true };

    private static async Task AddTextAsync(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);

        await using var stream = entry.Open();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await writer.WriteAsync(text);
    }

    /// <summary>Reads the last <paramref name="maxBytes"/> of a file another process may be writing (the logger).</summary>
    private static async Task<string> ReadSharedAsync(string path, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var truncated = stream.Length > maxBytes;

        if (truncated)
            stream.Seek(-maxBytes, SeekOrigin.End);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(cancellationToken);

        return truncated ? "[earlier lines trimmed]\n" + text[(text.IndexOf('\n') + 1)..] : text;
    }
}

/// <summary>Removes secrets and the user's home folder from text that goes into a diagnostics bundle.</summary>
public static class DiagnosticsRedactor
{
    public const string Redacted = "<redacted>";

    /// <summary>Setting names whose values are secret.</summary>
    static readonly Regex SecretKey = new(
        @"(token|password|passwd|secret|apikey|api_key|privatekey|credential|cookie|connectionstring|authorization)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex YamlLine = new(@"^(?<indent>\s*(?:-\s+)?)(?<key>[^:#\s][^:#]*?)\s*:(?<value>.*)$", RegexOptions.Compiled);

    static readonly (Regex Pattern, string Replacement)[] TextRules =
    [
        // Authorization headers and bearer tokens
        (new Regex(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled), "$1 " + Redacted),
        // JWTs anywhere
        (new Regex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*", RegexOptions.Compiled), Redacted),
        // key=value and "key": "value" pairs with a secret-looking key (query strings, JSON, log fields)
        (new Regex(@"(?i)(""?[A-Za-z_]*(?:token|password|secret|apikey|api_key|key)""?\s*[:=]\s*[""']?)([^""'&\s,}]+)", RegexOptions.Compiled), "$1" + Redacted),
    ];

    /// <summary>
    /// Redacts the values of secret-looking keys in a YAML document. A secret key that opens a block
    /// (no value on its line) has the whole block redacted.
    /// </summary>
    public static string RedactYaml(string yaml)
    {
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length);
        int? blockIndent = null;

        foreach (var line in lines)
        {
            var indent = line.Length - line.TrimStart().Length;

            if (blockIndent is { } open)
            {
                if (line.Trim().Length == 0 || indent > open)
                {
                    if (line.Trim().Length > 0)
                        output.Add(new string(' ', indent) + "# " + Redacted);
                    continue;
                }

                blockIndent = null;
            }

            var match = YamlLine.Match(line);

            if (match.Success && SecretKey.IsMatch(match.Groups["key"].Value))
            {
                var value = match.Groups["value"].Value.Trim();

                if (value.Length == 0 || value is "|" or ">" or "|-" or ">-")
                {
                    output.Add(line);
                    blockIndent = indent;
                }
                else if (value is "''" or "\"\"" or "null" or "~")
                    output.Add(line);
                else
                    output.Add($"{match.Groups["indent"].Value}{match.Groups["key"].Value}: '{Redacted}'");

                continue;
            }

            output.Add(line);
        }

        return RedactText(string.Join("\n", output));
    }

    /// <summary>Redacts tokens, secret key/value pairs and the user's home folder in free text.</summary>
    public static string RedactText(string text)
    {
        foreach (var (pattern, replacement) in TextRules)
            text = pattern.Replace(text, replacement);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrEmpty(home) && home.Length > 3)
        {
            text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(home.Replace("\\", "\\\\"), "~", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(home.Replace('\\', '/'), "~", StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }
}
