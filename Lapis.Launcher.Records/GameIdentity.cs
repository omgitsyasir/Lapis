using System.Globalization;
using System.Text;

namespace Lapis.Launcher.Records;

/// <summary>
/// A game's canonical identity, <c>{namespace}:{key}</c>: <c>steam:{AppID}</c>, <c>gog:{id}</c> or
/// <c>local:{slug}</c>. Namespaces are lowercase ASCII letters, digits and hyphens; keys are any text without
/// whitespace or control characters. A record's canonical id can change (a <c>local:</c> game later found to
/// be <c>steam:70</c>); the old one is kept as a <see cref="Models.GameIdentityAlias"/>, and records are keyed
/// by their own immutable <see cref="Models.GameRecord.Id"/>, never by the canonical id.
/// </summary>
public readonly record struct GameIdentity(string Namespace, string Key)
{
    public const string Steam = "steam";
    public const string Gog = "gog";
    public const string Local = "local";

    public const int MaxLength = 160;
    public const int MaxSlugLength = 96;

    public override string ToString() => $"{Namespace}:{Key}";

    public static GameIdentity ForSteam(string appId)
        => IsDigits(appId) ? new(Steam, appId.TrimStart('0') is { Length: > 0 } trimmed ? trimmed : "0")
                           : throw new ArgumentException($"A Steam AppID is digits only: '{appId}'", nameof(appId));

    public static GameIdentity ForGog(string id)
        => IsDigits(id) ? new(Gog, id) : throw new ArgumentException($"A GOG id is digits only: '{id}'", nameof(id));

    public static GameIdentity ForLocal(string title) => new(Local, Slug(title));

    public static GameIdentity Parse(string value)
        => TryParse(value, out var identity) ? identity : throw new FormatException($"Not a canonical game id: '{value}'");

    /// <summary>Parses <c>namespace:key</c>, lowercasing the namespace; the key is kept as written.</summary>
    public static bool TryParse(string? value, out GameIdentity identity)
    {
        identity = default;

        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
            return false;

        var colon = value.IndexOf(':');

        if (colon <= 0 || colon == value.Length - 1)
            return false;

        var ns = value[..colon].ToLowerInvariant();
        var key = value[(colon + 1)..];

        if (!ns.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            return false;

        if (key.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return false;

        if (ns is Steam or Gog && !IsDigits(key))
            return false;

        identity = new GameIdentity(ns, key);
        return true;
    }

    /// <summary>
    /// A title as a slug: accents dropped, lowercase ASCII letters and digits, everything else one hyphen,
    /// at most <see cref="MaxSlugLength"/> characters; "game" when nothing is left.
    /// </summary>
    public static string Slug(string? title)
    {
        var builder = new StringBuilder();
        var pendingHyphen = false;

        foreach (var c in (title ?? "").Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            var lower = char.ToLowerInvariant(c);

            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (pendingHyphen && builder.Length > 0)
                    builder.Append('-');

                pendingHyphen = false;
                builder.Append(lower);

                if (builder.Length >= MaxSlugLength)
                    break;
            }
            else
            {
                pendingHyphen = true;
            }
        }

        return builder.Length == 0 ? "game" : builder.ToString().TrimEnd('-');
    }

    private static bool IsDigits(string? value) => !string.IsNullOrEmpty(value) && value.All(char.IsAsciiDigit);
}
