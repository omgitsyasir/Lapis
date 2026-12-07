using System;
using System.IO;
using System.Text.RegularExpressions;

namespace LANCommander.Launcher.Custom.Bridges;

/// <summary>
/// Fills the placeholders Bridge Profiles may use in endpoints, environment variables and bridge settings:
/// <c>{gameId}</c>, <c>{userId}</c> (empty when unknown), <c>{pid}</c> (the launcher's process id: the
/// game's isn't known until after its environment is set), <c>{installDir}</c> and <c>{tempDir}</c>.
/// Names are matched ignoring case; unknown placeholders are left as they are.
/// </summary>
public sealed partial class BridgePlaceholders(Guid gameId, Guid? userId, string? installDirectory)
{
    [GeneratedRegex(@"\{(?<name>[A-Za-z]+)\}")]
    private static partial Regex Placeholder();

    public string Resolve(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        return Placeholder().Replace(value, match => match.Groups["name"].Value.ToLowerInvariant() switch
        {
            "gameid" => gameId.ToString(),
            "userid" => userId?.ToString() ?? "",
            "pid" => Environment.ProcessId.ToString(),
            "installdir" => installDirectory ?? "",
            "tempdir" => Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            _ => match.Value,
        });
    }
}
