using System;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace LANCommander.Launcher.Custom.CloudSync;

public enum SaveTransferKind
{
    Download,
    Upload,
}

/// <summary>A save request recognised from its route, as <c>SaveClient</c> builds them.</summary>
/// <param name="GameId">The game (manifest) id in the route; null for a download by save id.</param>
public sealed record SaveTransfer(Guid? GameId, SaveTransferKind Kind)
{
    // /api/Saves/Game/{gameId}/Latest, .../Latest/Download, .../Upload
    private static readonly Regex GameRoute = new(
        @"/api/Saves/Game/(?<id>[0-9a-fA-F\-]{36})/(?<rest>[^?]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // /api/Saves/{saveId}/Download (a specific save, from the Manage dialog)
    private static readonly Regex SaveRoute = new(
        @"/api/Saves/[0-9a-fA-F\-]{36}/Download",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static SaveTransfer? TryParse(HttpRequestMessage request)
    {
        var path = request.RequestUri?.IsAbsoluteUri == true
            ? request.RequestUri.AbsolutePath
            : request.RequestUri?.OriginalString;

        if (string.IsNullOrEmpty(path) || path.IndexOf("/api/Saves/", StringComparison.OrdinalIgnoreCase) < 0)
            return null;

        var match = GameRoute.Match(path);

        if (match.Success && Guid.TryParse(match.Groups["id"].Value, out var gameId))
        {
            var rest = match.Groups["rest"].Value.TrimEnd('/');

            if (rest.Equals("Upload", StringComparison.OrdinalIgnoreCase))
                return new SaveTransfer(gameId, SaveTransferKind.Upload);

            if (rest.StartsWith("Latest", StringComparison.OrdinalIgnoreCase))
                return new SaveTransfer(gameId, SaveTransferKind.Download);

            return null;
        }

        return SaveRoute.IsMatch(path) ? new SaveTransfer(null, SaveTransferKind.Download) : null;
    }
}
