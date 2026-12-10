namespace Lapis.Launcher.Records;

/// <summary>Where a <see cref="Models.SourceBinding"/> says a game comes from.</summary>
public static class SourceProviders
{
    /// <summary>
    /// A Lapis (or stock LANCommander) server's game: scope is the server's key (its URL's scheme, host and
    /// port, lowercase), external key the server's game id (lowercase GUID).
    /// </summary>
    public const string LapisServer = "lapis-server";

    public const string Steam = "steam";
    public const string Gog = "gog";

    /// <summary>A game Lapis found or was given on this machine, with no other source.</summary>
    public const string Local = "local";
}

/// <summary>What a save or config path entry came from; entries are replaced per source.</summary>
public static class PathSources
{
    /// <summary>The install's manifest (<c>.lancommander/{gameId}/Manifest.yml</c>), from the server.</summary>
    public const string Manifest = "manifest";

    /// <summary>LapisPacker's <c>lapis_manifest.json</c> in the install folder.</summary>
    public const string LapisPacker = "lapispacker";

    /// <summary>The server's Lapis config paths (<c>/api/Custom/Games/{id}/ConfigPaths</c>).</summary>
    public const string Server = "server";

    public const string Manual = "manual";
}
