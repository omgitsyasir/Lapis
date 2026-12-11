using System;
using System.Collections.Generic;
using System.Linq;
using Lapis.Launcher.Records;
using Lapis.SDK.Models;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>
/// A Lapis (or stock LANCommander) server the player has added. Kept in <c>lapis.db</c>
/// (<see cref="ServerProfileStore"/>); one per server key. The active one is mirrored into
/// <c>Settings.yml</c>'s <c>Authentication</c>, which is what the SDK reads.
/// </summary>
public sealed record ServerProfile
{
    public Guid Id { get; init; }

    public string DisplayName { get; init; } = "";

    /// <summary>The server's address; its scheme, host and port are its <see cref="ServerKey"/>.</summary>
    public required Uri BaseUrl { get; init; }

    /// <summary>Scheme, host and port, lowercase: the scope of this server's game bindings in <c>records.db</c>.</summary>
    public string ServerKey => ServerCatalogWriter.ServerKey(BaseUrl);

    public string? UserName { get; init; }

    /// <summary>The server's sign-in, as last seen; stored protected.</summary>
    public AuthToken? Token { get; init; }

    /// <summary>Headers sent with every request to this server, such as a reverse proxy's access token.</summary>
    public IReadOnlyList<ServerProxyHeader> ProxyHeaders { get; init; } = [];

    public DateTime CreatedOn { get; init; }

    public DateTime? LastConnectedOn { get; init; }

    /// <summary>Whether <paramref name="uri"/> goes to this server (same scheme, host and port).</summary>
    public bool Serves(Uri? uri) => ServerProfiles.SameServer(uri, BaseUrl);

    public bool Equals(ServerProfile? other)
        => other is not null
           && Id == other.Id
           && DisplayName == other.DisplayName
           && BaseUrl == other.BaseUrl
           && UserName == other.UserName
           && ServerProfiles.SameToken(Token, other.Token)
           && ProxyHeaders.SequenceEqual(other.ProxyHeaders)
           && CreatedOn == other.CreatedOn
           && LastConnectedOn == other.LastConnectedOn;

    public override int GetHashCode() => HashCode.Combine(Id, BaseUrl, DisplayName);
}

/// <param name="IsSecret">Stored protected and never shown again in full (a token, a password).</param>
public sealed record ServerProxyHeader(string Name, string Value, bool IsSecret)
{
    /// <summary>Headers Lapis or the SDK set themselves; a profile can't override them.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Host", "Content-Length", "Content-Type", "Connection", "Transfer-Encoding", "Upgrade",
        "Cookie", "X-API-Version", "X-Ping",
    };

    /// <summary>Null when the header can be sent, else why not.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "A header needs a name.";

        if (!Name.All(IsTokenChar))
            return $"'{Name}' isn't a valid header name: use letters, digits and - only.";

        if (Reserved.Contains(Name) || Name.StartsWith("X-Lapis-", StringComparison.OrdinalIgnoreCase))
            return $"'{Name}' is set by Lapis itself.";

        if (Value == null || Value.Any(c => c is '\r' or '\n' or '\0'))
            return $"The value of '{Name}' can't contain line breaks.";

        return null;
    }

    private static bool IsTokenChar(char c)
        => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.' or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '^' or '`' or '|' or '~';
}

public static class ServerProfiles
{
    /// <summary>Whether two addresses are the same server: scheme, host and port, ignoring case.</summary>
    public static bool SameServer(Uri? a, Uri? b)
        => a is { IsAbsoluteUri: true } && b is { IsAbsoluteUri: true }
           && string.Equals(a.GetLeftPart(UriPartial.Authority), b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>A server address as a profile keeps it: absolute http(s), with a trailing slash. Null when it isn't one.</summary>
    public static Uri? Normalize(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;

        var text = address.Trim();

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            return null;

        var builder = new UriBuilder(uri) { Query = "", Fragment = "" };

        if (!builder.Path.EndsWith('/'))
            builder.Path += "/";

        return builder.Uri;
    }

    internal static bool SameToken(AuthToken? a, AuthToken? b)
        => ReferenceEquals(a, b)
           || (a != null && b != null && a.AccessToken == b.AccessToken && a.RefreshToken == b.RefreshToken && a.Expiration == b.Expiration);

    internal static bool IsEmpty(AuthToken? token)
        => token == null || (string.IsNullOrEmpty(token.AccessToken) && string.IsNullOrEmpty(token.RefreshToken));
}
