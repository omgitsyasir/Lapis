using System;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lapis.Custom.Contracts;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Updates;

/// <summary>
/// Settings → About → Lapis Updates: which GitHub repository releases come from (<c>owner/name</c>, default
/// Lapis's own) and whether the launcher looks for one on startup. Kept in lapis.db (<c>updates:settings</c>).
/// </summary>
public sealed partial class LapisUpdateSettings(LapisStore store, ILogger<LapisUpdateSettings>? logger = null)
{
    public const string StoreKey = "updates:settings";

    public const string DefaultRepository = LapisVersionInfo.RepositoryOwner + "/" + LapisVersionInfo.RepositoryName;

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryPattern();

    public sealed record Values(string? Repository = null, bool CheckOnStartup = true);

    public Values Current
    {
        get
        {
            try
            {
                if (store.Get(StoreKey) is { } json && JsonSerializer.Deserialize<Values>(json) is { } saved)
                    return saved;
            }
            catch (Exception ex)
            {
                logger?.LogDebug(ex, "[Updates] Ignoring unreadable update settings");
            }

            return new Values();
        }
    }

    /// <summary>The repository to read releases from: the saved one if it's a valid <c>owner/name</c>, else Lapis's.</summary>
    public string Repository => Normalize(Current.Repository) ?? DefaultRepository;

    public bool CheckOnStartup => Current.CheckOnStartup;

    /// <summary>Saves the repository; empty means the default. False (nothing saved) for one that isn't <c>owner/name</c>.</summary>
    public bool SetRepository(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            Save(Current with { Repository = null });
            return true;
        }

        if (Normalize(repository) is not { } normalized)
            return false;

        Save(Current with { Repository = string.Equals(normalized, DefaultRepository, StringComparison.OrdinalIgnoreCase) ? null : normalized });
        return true;
    }

    public void SetCheckOnStartup(bool value) => Save(Current with { CheckOnStartup = value });

    /// <summary><c>owner/name</c>, also from a <c>https://github.com/owner/name</c> URL; null if it isn't one.</summary>
    public static string? Normalize(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
            return null;

        var value = repository.Trim();

        foreach (var prefix in new[] { "https://github.com/", "http://github.com/", "github.com/" })
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }
        }

        value = value.TrimEnd('/');
        if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            value = value[..^4];

        return RepositoryPattern().IsMatch(value) ? value : null;
    }

    private void Save(Values values) => store.Set(StoreKey, JsonSerializer.Serialize(values));
}
