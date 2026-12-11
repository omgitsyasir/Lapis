namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// The key a game is known by across sources: <c>steam:{AppID}</c>, <c>gog:{id}</c> or <c>local:{slug}</c>,
/// the same text as a record's canonical id. A key can change (a <c>local:</c> game later found to be
/// <c>steam:70</c>), so it routes and matches, but never stands in for a record's id.
/// </summary>
public readonly record struct CatalogKey
{
    public const string Steam = "steam";
    public const string Gog = "gog";
    public const string Local = "local";

    private CatalogKey(string ns, string key)
    {
        Namespace = ns;
        Key = key;
    }

    public string Namespace { get; }
    public string Key { get; }

    public bool IsEmpty => string.IsNullOrEmpty(Namespace);
    public bool IsStore => Namespace is Steam or Gog;
    public bool IsLocal => Namespace == Local;

    public override string ToString() => IsEmpty ? "" : $"{Namespace}:{Key}";

    public static CatalogKey ForSteam(long appId) => new(Steam, appId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static CatalogKey Parse(string value)
        => TryParse(value, out var key) ? key : throw new FormatException($"Not a catalog key: '{value}'");

    /// <summary>Parses <c>namespace:key</c>; the namespace is lowercased, store keys must be digits.</summary>
    public static bool TryParse(string? value, out CatalogKey key)
    {
        key = default;

        if (string.IsNullOrWhiteSpace(value) || value.Length > 160)
            return false;

        var colon = value.IndexOf(':');

        if (colon <= 0 || colon == value.Length - 1)
            return false;

        var ns = value[..colon].ToLowerInvariant();
        var rest = value[(colon + 1)..];

        if (!ns.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            return false;

        if (rest.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return false;

        if (ns is Steam or Gog && !rest.All(char.IsAsciiDigit))
            return false;

        key = new CatalogKey(ns, rest);
        return true;
    }

    /// <summary>The Steam AppID, for a <c>steam:</c> key.</summary>
    public bool TryGetSteamAppId(out long appId)
    {
        appId = 0;
        return Namespace == Steam && long.TryParse(Key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out appId);
    }
}
