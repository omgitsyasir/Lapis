using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Lapis.Launcher.Drivers.Depot;

/// <summary>How an external tool is started and how its output is read.</summary>
public static partial class ExternalToolProcess
{
    public const int MaxLogLines = 500;

    /// <summary>The process a run would start, without starting it.</summary>
    public static ProcessStartInfo StartInfo(ExternalTool tool, ExternalToolContext context)
    {
        var command = ExternalToolArguments.Fill(tool.Command.Trim(), context);
        var arguments = ExternalToolArguments.Expand(tool.Arguments, context);
        var extension = Path.GetExtension(command).ToLowerInvariant();

        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(tool.WorkingDirectory) ? context.InstallDir : ExternalToolArguments.Fill(tool.WorkingDirectory, context),
        };

        // Scripts go through their interpreter; everything else runs as is
        if (extension == ".ps1")
        {
            info.FileName = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(command);
        }
        else if (extension == ".sh" && !OperatingSystem.IsWindows())
        {
            info.FileName = "/bin/sh";
            info.ArgumentList.Add(command);
        }
        else
        {
            info.FileName = command;
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        info.Environment["LAPIS_APP_ID"] = context.AppId.ToString(CultureInfo.InvariantCulture);
        info.Environment["LAPIS_TITLE"] = context.Title;
        info.Environment["LAPIS_INSTALL_DIR"] = context.InstallDir;
        info.Environment["LAPIS_INSTALL_ROOT"] = context.InstallRoot;

        return info;
    }

    /// <summary>The last percentage in a line of output (0–100), if any.</summary>
    public static double? ReadProgress(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return null;

        double? found = null;

        foreach (Match match in Percent().Matches(line))
            if (double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 100)
                found = value;

        return found;
    }

    [GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%")]
    private static partial Regex Percent();
}
