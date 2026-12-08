using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Compatibility;

/// <summary>
/// Where Windows' profile variables point inside a Wine prefix: <c>%USERPROFILE%</c> is
/// <c>{prefix}/drive_c/users/{user}</c> (<c>steamuser</c> under Proton), <c>%APPDATA%</c> and
/// <c>%LOCALAPPDATA%</c> are its <c>AppData/Roaming</c> and <c>AppData/Local</c>, <c>%PROGRAMDATA%</c> is
/// <c>drive_c/ProgramData</c> and <c>%PUBLIC%</c> is <c>drive_c/users/Public</c>.
/// </summary>
public static partial class PrefixSavePaths
{
    /// <summary>Each variable, under the spellings save paths use (Linux variables are case-sensitive).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Spellings = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["USERPROFILE"] = ["USERPROFILE", "UserProfile", "userprofile"],
        ["APPDATA"] = ["APPDATA", "AppData", "appdata"],
        ["LOCALAPPDATA"] = ["LOCALAPPDATA", "LocalAppData", "localappdata"],
        ["PROGRAMDATA"] = ["PROGRAMDATA", "ProgramData", "programdata"],
        ["PUBLIC"] = ["PUBLIC", "Public", "public"],
    };

    /// <summary>The variables' values for a prefix, by canonical (upper-case) name.</summary>
    public static IReadOnlyDictionary<string, string> Map(string winePrefix, string userName)
    {
        var driveC = Path.Combine(winePrefix, "drive_c");
        var profile = Path.Combine(driveC, "users", userName);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USERPROFILE"] = profile,
            ["APPDATA"] = Path.Combine(profile, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(profile, "AppData", "Local"),
            ["PROGRAMDATA"] = Path.Combine(driveC, "ProgramData"),
            ["PUBLIC"] = Path.Combine(driveC, "users", "Public"),
        };
    }

    /// <summary>
    /// Expands the profile variables of a Windows save path (any case, either slash) into the prefix, the way the
    /// SDK's expansion does once <see cref="PrefixSaveEnvironment"/> has set them. Unknown variables stay.
    /// </summary>
    public static string Translate(string windowsPath, string winePrefix, string userName)
    {
        var map = Map(winePrefix, userName);
        var normalized = windowsPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

        return Variable().Replace(normalized, match =>
            map.TryGetValue(match.Groups["name"].Value.ToUpperInvariant(), out var value) ? value : match.Value);
    }

    [GeneratedRegex("%(?<name>[A-Za-z_]+)%")]
    private static partial Regex Variable();
}

/// <summary>
/// Makes the SDK's save sync read and write a Wine game's saves inside its prefix on Linux. The SDK expands save
/// paths with <see cref="Environment.ExpandEnvironmentVariables(string)"/> (and folds them back on upload with the
/// same variables), so this sets <c>USERPROFILE</c>, <c>APPDATA</c>, <c>LOCALAPPDATA</c>, <c>PROGRAMDATA</c> and
/// <c>PUBLIC</c> in the launcher's own environment to the prefix of the game being synced, and clears them for a
/// game that runs natively. Nothing on Linux reads these otherwise, and they're taken back out of every game's own
/// environment (Wine sets its own). Activated by launches and by the save requests for a game
/// (<see cref="PrefixSaveEnvironmentHandler"/>), so a download, an exit upload or a manual transfer each see the
/// right prefix; one game's transfer at a time, like the SDK's.
/// </summary>
public sealed class PrefixSaveEnvironment(Func<Guid, Task<(string WinePrefix, string UserName)?>> resolve, ILogger<PrefixSaveEnvironment>? logger = null)
{
    private readonly object _lock = new();
    private Guid? _active;

    /// <summary>The game whose prefix the variables point at, if any.</summary>
    public Guid? ActiveGame => _active;

    /// <summary>Points the variables at <paramref name="gameId"/>'s prefix, or clears them when it runs natively.</summary>
    public async Task ActivateAsync(Guid gameId)
    {
        if (!OperatingSystem.IsLinux())
            return;

        (string WinePrefix, string UserName)? target;

        try
        {
            target = await resolve(gameId);
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[Compat] Couldn't resolve game {GameId}'s prefix for save paths", gameId);
            target = null;
        }

        if (target is { } prefix)
            Activate(gameId, prefix.WinePrefix, prefix.UserName);
        else
            Clear();
    }

    /// <summary>Points the variables at a prefix already known, such as the one a launch was just planned into.</summary>
    public void Activate(Guid gameId, string winePrefix, string userName)
    {
        if (!OperatingSystem.IsLinux())
            return;

        lock (_lock)
        {
            foreach (var (name, value) in PrefixSavePaths.Map(winePrefix, userName))
            {
                foreach (var spelling in PrefixSavePaths.Spellings[name])
                    Environment.SetEnvironmentVariable(spelling, value);
            }

            if (_active != gameId)
                logger?.LogDebug("[Compat] Save paths for game {GameId} resolve into {Prefix}", gameId, winePrefix);

            _active = gameId;
        }
    }

    public void Clear()
    {
        if (!OperatingSystem.IsLinux())
            return;

        lock (_lock)
        {
            if (_active == null)
                return;

            foreach (var spelling in PrefixSavePaths.Spellings.Values.SelectMany(s => s))
                Environment.SetEnvironmentVariable(spelling, null);

            _active = null;
        }
    }

    /// <summary>Takes the variables this set back out of a child's environment, unless something else gave them another value.</summary>
    public static void RemoveFrom(IDictionary<string, string?> environment)
    {
        if (!OperatingSystem.IsLinux())
            return;

        foreach (var spelling in PrefixSavePaths.Spellings.Values.SelectMany(s => s))
        {
            if (environment.TryGetValue(spelling, out var value) && value == Environment.GetEnvironmentVariable(spelling))
                environment.Remove(spelling);
        }
    }
}

/// <summary>
/// Activates <see cref="PrefixSaveEnvironment"/> for the game in a save request's route
/// (<c>/api/Saves/Game/{gameId}...</c>): listing, checking the latest and uploading all go there, and the SDK
/// asks for the latest before it extracts a download.
/// </summary>
public sealed partial class PrefixSaveEnvironmentHandler(PrefixSaveEnvironment environment) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() && TryGetGameId(request.RequestUri) is { } gameId)
            await environment.ActivateAsync(gameId);

        return await base.SendAsync(request, cancellationToken);
    }

    public static Guid? TryGetGameId(Uri? uri)
    {
        if (uri == null)
            return null;

        var match = SaveRoute().Match(uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString);

        return match.Success && Guid.TryParse(match.Groups["id"].Value, out var id) ? id : null;
    }

    [GeneratedRegex(@"/api/Saves/Game/(?<id>[0-9a-fA-F-]{32,36})(?:[/?]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SaveRoute();
}
